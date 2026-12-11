using Npgsql;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MinimalApi.Extensions.Npgsql.MessageQueue;

/// <summary>
/// Deletes events older than <see cref="NpgsqlMessageQueueOptions.EventRetention"/>.
/// Queue messages need no sweeping: completed rows are deleted on ACK, expired in-flight rows
/// are reclaimed by the next <c>ReceiveAsync</c>, and dead letters are kept for inspection.
/// </summary>
internal sealed class NpgsqlMessageQueueCleanupService : BackgroundService
{
    private readonly NpgsqlMessageQueueOptions _options;
    private readonly ILogger<NpgsqlMessageQueueCleanupService> _logger;
    private readonly string _deleteExpiredEventsSql;

    public NpgsqlMessageQueueCleanupService(
        IOptions<NpgsqlMessageQueueOptions> options,
        ILogger<NpgsqlMessageQueueCleanupService> logger)
    {
        _options = options.Value;
        _logger = logger;
        var schema = _options.Validate();

        _deleteExpiredEventsSql = $"""
            DELETE FROM {schema}.event
            WHERE id IN (
                SELECT id FROM {schema}.event
                WHERE created_at < now() - make_interval(secs => $1::double precision)
                LIMIT 1000
            )
            """;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.EnableCleanup) return;

        using var timer = new PeriodicTimer(_options.CleanupInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await CleanupOnceAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // host shutting down
        }
    }

    private async Task CleanupOnceAsync(CancellationToken token)
    {
        try
        {
            await using var conn = new NpgsqlConnection(_options.ConnectionString);
            await conn.OpenAsync(token).ConfigureAwait(false);
            await MqSchema.EnsureAsync(_options, conn, token).ConfigureAwait(false);

            int deleted;
            do
            {
                await using var cmd = new NpgsqlCommand(_deleteExpiredEventsSql, conn);
                cmd.Parameters.Add(new NpgsqlParameter
                {
                    NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Double,
                    Value = _options.EventRetention.TotalSeconds,
                });
                deleted = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            while (deleted == 1000 && !token.IsCancellationRequested);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "NpgsqlMessageQueue event cleanup failed. Will retry at the next interval.");
        }
    }
}
