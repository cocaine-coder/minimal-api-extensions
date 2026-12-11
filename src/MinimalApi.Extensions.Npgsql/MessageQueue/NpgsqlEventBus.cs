using Npgsql;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NpgsqlTypes;

namespace MinimalApi.Extensions.Npgsql.MessageQueue;

/// <summary>
/// <see cref="IEventBus"/> implementation: append-only event table + per-subscriber cursor,
/// with LISTEN/NOTIFY as the wake-up signal and polling as the fallback.
/// </summary>
public sealed class NpgsqlEventBus : IEventBus
{
    private readonly NpgsqlMessageQueueOptions _options;
    private readonly IMessageSerializer _serializer;
    private readonly ILogger<NpgsqlEventBus>? _logger;
    private readonly string _publishSql;
    private readonly string _initCursorSql;
    private readonly string _readCursorSql;
    private readonly string _readSql;
    private readonly string _advanceSql;

    public NpgsqlEventBus(IOptions<NpgsqlMessageQueueOptions> options, ILogger<NpgsqlEventBus>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        var schema = _options.Validate();
        _serializer = _options.Serializer ?? new JsonMessageSerializer(_options.JsonSerializerOptions);
        _logger = logger;

        // Single statement: Npgsql auto-prepares hot commands and prepared statements reject multi-command batches.
        // The NOTIFY rides in RETURNING so the wake-up signal is emitted by the same statement that writes the event.
        _publishSql = $"""
            INSERT INTO {schema}.event (topic, payload, payload_type) VALUES ($1, $2, $3)
            RETURNING pg_notify('{MqSchema.NotifyChannel}', topic)
            """;

        _initCursorSql = $"""
            INSERT INTO {schema}.subscription (topic, subscriber, last_id)
            SELECT $1, $2, COALESCE(MAX(id), 0) FROM {schema}.event WHERE topic = $1
            ON CONFLICT (topic, subscriber) DO NOTHING
            """;

        _readCursorSql = $"SELECT last_id FROM {schema}.subscription WHERE topic = $1 AND subscriber = $2";

        _readSql = $"""
            SELECT id, payload FROM {schema}.event
            WHERE topic = $1 AND id > $2
            ORDER BY id
            LIMIT $3
            """;

        _advanceSql = $"UPDATE {schema}.subscription SET last_id = $3 WHERE topic = $1 AND subscriber = $2 AND last_id < $3";
    }

    /// <inheritdoc />
    public async Task PublishAsync<T>(string topic, T @event, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(topic);

        await using var conn = new NpgsqlConnection(_options.ConnectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
        await MqSchema.EnsureAsync(_options, conn, cancellationToken).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(_publishSql, conn);
        cmd.Parameters.AddWithValue(topic);
        cmd.Parameters.AddWithValue(_serializer.Serialize(@event));
        cmd.Parameters.AddWithValue(typeof(T).AssemblyQualifiedName ?? typeof(T).FullName ?? typeof(T).Name);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SubscribeAsync<T>(
        string topic,
        string subscriber,
        Func<T, CancellationToken, Task> handler,
        CancellationToken stoppingToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(topic);
        ArgumentException.ThrowIfNullOrEmpty(subscriber);
        ArgumentNullException.ThrowIfNull(handler);

        // Dedicated connection: LISTEN is session state and must not travel through pooling round trips.
        await using var conn = new NpgsqlConnection(BuildListenConnectionString());
        await conn.OpenAsync(stoppingToken).ConfigureAwait(false);
        await MqSchema.EnsureAsync(_options, conn, stoppingToken).ConfigureAwait(false);
        await using (var listenCmd = new NpgsqlCommand($"LISTEN \"{MqSchema.NotifyChannel}\"", conn))
        {
            await listenCmd.ExecuteNonQueryAsync(stoppingToken).ConfigureAwait(false);
        }

        long cursor;
        await using (var initCmd = new NpgsqlCommand(_initCursorSql, conn))
        {
            initCmd.Parameters.AddWithValue(topic);
            initCmd.Parameters.AddWithValue(subscriber);
            await initCmd.ExecuteNonQueryAsync(stoppingToken).ConfigureAwait(false);
        }

        await using (var readCmd = new NpgsqlCommand(_readCursorSql, conn))
        {
            readCmd.Parameters.AddWithValue(topic);
            readCmd.Parameters.AddWithValue(subscriber);
            cursor = Convert.ToInt64(await readCmd.ExecuteScalarAsync(stoppingToken).ConfigureAwait(false));
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var batch = await ReadBatchAsync(conn, topic, cursor, stoppingToken).ConfigureAwait(false);

                if (batch.Count == 0)
                {
                    // Sleep until a NOTIFY arrives or the poll interval elapses (NOTIFY can be missed; the cursor cannot).
                    await conn.WaitAsync(_options.SubscribePollInterval, stoppingToken).ConfigureAwait(false);
                    continue;
                }

                foreach (var (id, payload) in batch)
                {
                    T message;
                    try
                    {
                        message = _serializer.Deserialize<T>(payload)!;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // Poison event for this subscriber's type: skip it so it cannot block the topic forever.
                        _logger?.LogError(ex, "NpgsqlEventBus: failed to deserialize event {Id} in topic {Topic}; skipped.", id, topic);
                        cursor = id;
                        await AdvanceAsync(conn, topic, subscriber, cursor, stoppingToken).ConfigureAwait(false);
                        continue;
                    }

                    try
                    {
                        await handler(message, stoppingToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // At-least-once: cursor stays put, the whole batch is retried after the poll interval.
                        _logger?.LogError(ex, "NpgsqlEventBus: handler for topic {Topic} failed on event {Id}; retrying.", topic, id);
                        await Task.Delay(_options.SubscribePollInterval, stoppingToken).ConfigureAwait(false);
                        break;
                    }

                    cursor = id;
                    await AdvanceAsync(conn, topic, subscriber, cursor, stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful shutdown: cancellation is the normal way to stop a subscriber loop.
        }
    }

    private async Task<List<(long Id, byte[] Payload)>> ReadBatchAsync(
        NpgsqlConnection conn, string topic, long cursor, CancellationToken token)
    {
        var batch = new List<(long, byte[])>(_options.SubscribeBatchSize);
        await using var cmd = new NpgsqlCommand(_readSql, conn);
        cmd.Parameters.AddWithValue(topic);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = cursor });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = _options.SubscribeBatchSize });

        await using var reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            batch.Add((reader.GetInt64(0), await reader.GetFieldValueAsync<byte[]>(1, token).ConfigureAwait(false)));
        }

        return batch;
    }

    private async Task AdvanceAsync(NpgsqlConnection conn, string topic, string subscriber, long id, CancellationToken token)
    {
        await using var cmd = new NpgsqlCommand(_advanceSql, conn);
        cmd.Parameters.AddWithValue(topic);
        cmd.Parameters.AddWithValue(subscriber);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = id });
        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    private string BuildListenConnectionString()
    {
        var builder = new NpgsqlConnectionStringBuilder(_options.ConnectionString);
        // A listening connection is long-lived; without a keepalive an idle subscriber's socket may be dropped.
        if (builder.KeepAlive == 0)
        {
            builder.KeepAlive = 15;
        }

        return builder.ConnectionString;
    }
}
