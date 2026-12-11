using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace MinimalApi.Extensions.Npgsql.Cache;

/// <summary>
/// An <see cref="IDistributedCache"/> backed by a PostgreSQL table, accessed through raw Npgsql.
/// Drop-in replacement for Redis in projects that already consume <c>Microsoft.Extensions.Caching.Abstractions</c>.
/// </summary>
/// <remarks>
/// Only the async members are supported: Npgsql has no sync API, so the sync methods throw
/// <see cref="NotSupportedException"/>, matching the behaviour of Microsoft's own SqlServer cache.
/// </remarks>
public sealed class NpgsqlCache : IDistributedCache
{
    private readonly NpgsqlCacheOptions _options;
    private readonly string _upsertSql;
    private readonly string _selectSql;
    private readonly string _deleteExpiredSql;
    private readonly string _touchSql;
    private readonly string _deleteSql;
    private readonly SemaphoreSlim _tableLock = new(1, 1);
    private volatile bool _tableCreated;

    public NpgsqlCache(IOptions<NpgsqlCacheOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        var table = _options.Validate();

        _upsertSql = $"""
            INSERT INTO {table} (cache_id, value, absolute_expires_at, sliding_seconds, expires_at)
            VALUES ($1, $2, $3, $4,
                    CASE
                        WHEN $3::timestamptz IS NULL AND $4::double precision IS NULL THEN NULL
                        WHEN $4::double precision IS NULL THEN $3::timestamptz
                        WHEN $3::timestamptz IS NULL THEN now() + make_interval(secs => $4::double precision)
                        ELSE LEAST($3::timestamptz, now() + make_interval(secs => $4::double precision))
                    END)
            ON CONFLICT (cache_id) DO UPDATE SET
                value = EXCLUDED.value,
                absolute_expires_at = EXCLUDED.absolute_expires_at,
                sliding_seconds = EXCLUDED.sliding_seconds,
                expires_at = EXCLUDED.expires_at
            """;

        _selectSql = $"""
            SELECT value,
                   CASE WHEN expires_at IS NOT NULL AND expires_at <= now() THEN TRUE ELSE FALSE END,
                   sliding_seconds
            FROM {table}
            WHERE cache_id = $1
            """;

        _deleteExpiredSql = $"""
            DELETE FROM {table}
            WHERE cache_id = $1 AND expires_at IS NOT NULL AND expires_at <= now()
            """;

        _touchSql = $"""
            UPDATE {table}
            SET expires_at = CASE
                                 WHEN absolute_expires_at IS NULL THEN now() + make_interval(secs => sliding_seconds)
                                 ELSE LEAST(absolute_expires_at, now() + make_interval(secs => sliding_seconds))
                             END
            WHERE cache_id = $1
              AND sliding_seconds IS NOT NULL
              AND (expires_at IS NULL OR expires_at > now())
            """;

        _deleteSql = $"DELETE FROM {table} WHERE cache_id = $1";
    }

    /// <inheritdoc />
    public byte[]? Get(string key) => throw NotSupported();

    /// <inheritdoc />
    public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(key);

        await using var conn = await OpenConnectionAsync(token).ConfigureAwait(false);

        byte[]? value = null;
        var expired = false;
        var hasSliding = false;
        await using (var cmd = new NpgsqlCommand(_selectSql, conn))
        {
            cmd.Parameters.AddWithValue(key);
            await using var reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
            if (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                expired = reader.GetBoolean(1);
                hasSliding = !await reader.IsDBNullAsync(2, token).ConfigureAwait(false);
                if (!expired) value = await reader.GetFieldValueAsync<byte[]>(0, token).ConfigureAwait(false);
            }
        }

        if (expired)
        {
            // Lazy delete. Guarded on expires_at so a concurrently rewritten (fresh) entry survives.
            await using var delCmd = new NpgsqlCommand(_deleteExpiredSql, conn);
            delCmd.Parameters.AddWithValue(key);
            await delCmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            return null;
        }

        if (value is not null && hasSliding)
        {
            await TouchAsync(conn, key, token).ConfigureAwait(false);
        }

        return value;
    }

    /// <inheritdoc />
    public void Refresh(string key) => throw NotSupported();

    /// <inheritdoc />
    public async Task RefreshAsync(string key, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(key);

        await using var conn = await OpenConnectionAsync(token).ConfigureAwait(false);
        await TouchAsync(conn, key, token).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Remove(string key) => throw NotSupported();

    /// <inheritdoc />
    public async Task RemoveAsync(string key, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(key);

        await using var conn = await OpenConnectionAsync(token).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(_deleteSql, conn);
        cmd.Parameters.AddWithValue(key);
        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw NotSupported();

    /// <inheritdoc />
    public async Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        var absolute = ResolveAbsoluteExpiration(options);
        var sliding = options.SlidingExpiration?.TotalSeconds;

        await using var conn = await OpenConnectionAsync(token).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(_upsertSql, conn);
        cmd.Parameters.AddWithValue(key);
        cmd.Parameters.AddWithValue(value);
        cmd.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.TimestampTz,
            Value = (object?)absolute ?? DBNull.Value,
        });
        cmd.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Double,
            Value = (object?)sliding ?? DBNull.Value,
        });
        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    /// <summary>
    /// Merges <see cref="DistributedCacheEntryOptions.AbsoluteExpiration"/> and
    /// <see cref="DistributedCacheEntryOptions.AbsoluteExpirationRelativeToNow"/> into the earlier UTC instant (per IDistributedCache spec).
    /// </summary>
    internal static DateTime? ResolveAbsoluteExpiration(DistributedCacheEntryOptions options)
    {
        DateTime? absolute = options.AbsoluteExpiration?.UtcDateTime;

        if (options.AbsoluteExpirationRelativeToNow is { } relative)
        {
            var relativeInstant = DateTime.UtcNow.Add(relative);
            absolute = absolute is null || relativeInstant < absolute.Value ? relativeInstant : absolute;
        }

        return absolute;
    }

    private async Task TouchAsync(NpgsqlConnection conn, string key, CancellationToken token)
    {
        await using var cmd = new NpgsqlCommand(_touchSql, conn);
        cmd.Parameters.AddWithValue(key);
        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    private async Task<NpgsqlConnection> OpenConnectionAsync(CancellationToken token)
    {
        var conn = new NpgsqlConnection(_options.ConnectionString);
        try
        {
            await conn.OpenAsync(token).ConfigureAwait(false);
            await EnsureTableAsync(conn, token).ConfigureAwait(false);
            return conn;
        }
        catch
        {
            await conn.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken token)
    {
        if (!_options.AutoCreateTable || _tableCreated) return;

        await _tableLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_tableCreated) return;

            var schema = $"\"{_options.SchemaName}\"";
            var table = $"\"{_options.SchemaName}\".\"{_options.TableName}\"";

            var unlogged = _options.UseUnloggedTable ? "UNLOGGED " : string.Empty;
            await using var cmd = new NpgsqlCommand($"""
                CREATE SCHEMA IF NOT EXISTS {schema};
                CREATE {unlogged}TABLE IF NOT EXISTS {table} (
                    cache_id text NOT NULL PRIMARY KEY,
                    value bytea NOT NULL,
                    expires_at timestamptz NULL,
                    absolute_expires_at timestamptz NULL,
                    sliding_seconds double precision NULL
                );
                CREATE INDEX IF NOT EXISTS ix_{_options.TableName}_expires_at ON {table} (expires_at) WHERE expires_at IS NOT NULL;
                """, conn);
            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);

            _tableCreated = true;
        }
        finally
        {
            _tableLock.Release();
        }
    }

    private static NotSupportedException NotSupported() => new(
        "NpgsqlCache only supports the async IDistributedCache APIs because Npgsql has no synchronous API. Use the *Async methods.");
}
