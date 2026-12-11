using Npgsql;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NpgsqlTypes;

namespace MinimalApi.Extensions.Npgsql.MessageQueue;

/// <summary>
/// <see cref="IWorkQueue"/> implementation on a PostgreSQL table using
/// <c>FOR UPDATE SKIP LOCKED</c> for contention-free multi-worker claiming.
/// </summary>
public sealed class NpgsqlWorkQueue : IWorkQueue
{
    private readonly NpgsqlMessageQueueOptions _options;
    private readonly IMessageSerializer _serializer;
    private readonly ILogger<NpgsqlWorkQueue>? _logger;
    private readonly string _enqueueSql;
    private readonly string _receiveSql;
    private readonly string _deadSql;
    private readonly string _completeSql;

    public NpgsqlWorkQueue(IOptions<NpgsqlMessageQueueOptions> options, ILogger<NpgsqlWorkQueue>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        var schema = _options.Validate();
        _serializer = _options.Serializer ?? new JsonMessageSerializer(_options.JsonSerializerOptions);
        _logger = logger;

        _enqueueSql = $"""
            INSERT INTO {schema}.message (queue, payload, payload_type, max_attempts, visibility_seconds, visible_at)
            VALUES ($1, $2, $3, $5, $6, now() + make_interval(secs => COALESCE($4::double precision, 0)))
            RETURNING id
            """;

        _receiveSql = $"""
            WITH victims AS (
                SELECT id FROM {schema}.message
                WHERE queue = $1 AND status IN (0, 1) AND visible_at <= now()
                ORDER BY id
                LIMIT $3
                FOR UPDATE SKIP LOCKED
            )
            UPDATE {schema}.message m
            SET attempts = m.attempts + 1,
                status = CASE WHEN m.attempts + 1 > m.max_attempts THEN 3 ELSE 1 END,
                visible_at = now() + make_interval(secs => COALESCE(m.visibility_seconds, $2::double precision))
            FROM victims v
            WHERE m.id = v.id
            RETURNING m.id, m.payload, m.attempts, m.status
            """;

        _deadSql = $"UPDATE {schema}.message SET status = 3 WHERE id = $1";

        _completeSql = $"DELETE FROM {schema}.message WHERE id = $1";
    }

    /// <inheritdoc />
    public async Task<long> EnqueueAsync<T>(
        string queue,
        T message,
        TimeSpan? visibilityTimeout = null,
        int? maxAttempts = null,
        TimeSpan? delay = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(queue);

        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(_enqueueSql, conn);
        cmd.Parameters.AddWithValue(queue);
        cmd.Parameters.AddWithValue(_serializer.Serialize(message));
        cmd.Parameters.AddWithValue(typeof(T).AssemblyQualifiedName ?? typeof(T).FullName ?? typeof(T).Name);
        cmd.Parameters.Add(Double(delay?.TotalSeconds));
        cmd.Parameters.Add(Int32(maxAttempts ?? _options.DefaultMaxAttempts));
        cmd.Parameters.Add(Double(visibilityTimeout?.TotalSeconds));
        return await ExecuteScalarLongAsync(cmd, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkItem<T>>> ReceiveAsync<T>(string queue, int maxCount = 1, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(queue);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCount, 1);

        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);

        // Read all claimed rows first: Npgsql forbids another command while the reader is open (no MARS).
        var claimed = new List<(long Id, byte[] Payload, int Attempts, short Status)>();
        await using (var cmd = new NpgsqlCommand(_receiveSql, conn))
        {
            cmd.Parameters.AddWithValue(queue);
            cmd.Parameters.Add(Double(_options.DefaultVisibilityTimeout.TotalSeconds));
            cmd.Parameters.Add(Int32(maxCount));

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                claimed.Add((
                    reader.GetInt64(0),
                    await reader.GetFieldValueAsync<byte[]>(1, cancellationToken).ConfigureAwait(false),
                    reader.GetInt32(2),
                    reader.GetInt16(3)));
            }
        }

        var items = new List<WorkItem<T>>(claimed.Count);
        foreach (var (id, payload, attempts, status) in claimed)
        {
            // The claim statement may have exhausted the attempt budget: dead-lettered, never delivered.
            if (status == 3) continue;

            T message;
            try
            {
                message = _serializer.Deserialize<T>(payload)!;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Poison payload for this consumer's type: park it in the DLQ instead of blocking the queue.
                _logger?.LogError(ex, "NpgsqlWorkQueue: failed to deserialize message {Id} in queue {Queue}; moved to dead letters.", id, queue);
                await using var deadCmd = new NpgsqlCommand(_deadSql, conn);
                deadCmd.Parameters.AddWithValue(id);
                await deadCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }

            items.Add(new WorkItem<T>(id, message, attempts));
        }

        return items;
    }

    /// <inheritdoc />
    public async Task CompleteAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(_completeSql, conn);
        cmd.Parameters.AddWithValue(id);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken token)
    {
        var conn = new NpgsqlConnection(_options.ConnectionString);
        try
        {
            await conn.OpenAsync(token).ConfigureAwait(false);
            await MqSchema.EnsureAsync(_options, conn, token).ConfigureAwait(false);
            return conn;
        }
        catch
        {
            await conn.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static NpgsqlParameter Double(double? value) => new()
    {
        NpgsqlDbType = NpgsqlDbType.Double,
        Value = (object?)value ?? DBNull.Value,
    };

    private static NpgsqlParameter Int32(int value) => new()
    {
        NpgsqlDbType = NpgsqlDbType.Integer,
        Value = value,
    };

    private static async Task<long> ExecuteScalarLongAsync(NpgsqlCommand cmd, CancellationToken token)
    {
        var result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
        return Convert.ToInt64(result);
    }
}
