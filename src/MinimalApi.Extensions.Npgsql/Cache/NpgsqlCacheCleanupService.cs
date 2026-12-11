using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace MinimalApi.Extensions.Npgsql.Cache;

/// <summary>
/// Periodically deletes expired cache rows so the table does not grow without bound.
/// Reads never see expired rows regardless; this only reclaims storage.
/// </summary>
internal sealed class NpgsqlCacheCleanupService : BackgroundService
{
    private readonly NpgsqlCacheOptions _options;
    private readonly ILogger<NpgsqlCacheCleanupService> _logger;
    private readonly string _deleteBatchSql;

    public NpgsqlCacheCleanupService(IOptions<NpgsqlCacheOptions> options, ILogger<NpgsqlCacheCleanupService> logger)
    {
        _options = options.Value;
        _logger = logger;
        // Validates at host startup even when cleanup is disabled, so bad config fails fast.
        var table = _options.Validate();
        _deleteBatchSql = $"""
            WITH victims AS (
                SELECT cache_id FROM {table}
                WHERE expires_at IS NOT NULL AND expires_at <= now()
                LIMIT $1
                FOR UPDATE SKIP LOCKED
            )
            DELETE FROM {table} e
            USING victims v WHERE e.cache_id = v.cache_id
            """;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.EnableExpiredCleanup) return;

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

            int deleted;
            do
            {
                await using var cmd = new NpgsqlCommand(_deleteBatchSql, conn);
                cmd.Parameters.AddWithValue(_options.CleanupBatchSize);
                deleted = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            while (deleted == _options.CleanupBatchSize && !token.IsCancellationRequested);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A cache cleanup must never take the app down; retry on the next tick.
            _logger.LogError(ex, "NpgsqlCache expired-entry cleanup failed. Will retry at the next interval.");
        }
    }
}
