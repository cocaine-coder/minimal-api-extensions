using System.Security.Cryptography;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace MinimalApi.Extensions.Npgsql.Tests;

using MinimalApi.Extensions.Npgsql.Cache;

/// <summary>
/// End-to-end tests against a real PostgreSQL instance.
/// Connection string comes from MINIMALAPI_NPGSQL_ITEST_CS, defaulting to the local dev server.
/// Each test uses a fresh table under the "cache_itest" schema, dropped afterwards.
/// </summary>
public sealed class NpgsqlCacheIntegrationTests : IAsyncLifetime
{
    private const string Schema = "cache_itest";

    private static readonly string ConnectionString =
        Environment.GetEnvironmentVariable("MINIMALAPI_NPGSQL_ITEST_CS")
        ?? "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=postgres";

    private readonly string _tableName = "itest_" + Guid.NewGuid().ToString("N")[..12];
    private NpgsqlCacheOptions _options = null!;
    private NpgsqlCache _cache = null!;

    public ValueTask InitializeAsync()
    {
        _options = new NpgsqlCacheOptions
        {
            ConnectionString = ConnectionString,
            SchemaName = Schema,
            TableName = _tableName,
            EnableExpiredCleanup = false,
        };
        _cache = new NpgsqlCache(Options.Create(_options));
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (!await DatabaseAvailable.Value) return;
        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{Schema}\" CASCADE", conn);
        await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    // Cached probe: integration tests skip (not fail) when no PostgreSQL is reachable,
    // so local runs without a database stay green. CI provides MINIMALAPI_NPGSQL_ITEST_CS.
    private static readonly Lazy<Task<bool>> DatabaseAvailable = new(ProbeDatabaseAsync, LazyThreadSafetyMode.ExecutionAndPublication);

    private static async Task<bool> ProbeDatabaseAsync()
    {
        try
        {
            var builder = new NpgsqlConnectionStringBuilder(ConnectionString) { Timeout = 3 };
            await using var conn = new NpgsqlConnection(builder.ConnectionString);
            await conn.OpenAsync();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task SkipIfNoDatabaseAsync()
    {
        if (!await DatabaseAvailable.Value)
            Assert.Skip("PostgreSQL not reachable; set MINIMALAPI_NPGSQL_ITEST_CS to run integration tests.");
    }

    private Task Delay(double seconds) =>
        Task.Delay(TimeSpan.FromSeconds(seconds), TestContext.Current.CancellationToken);

    private async Task<long> CountRowsAsync()
    {
        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = new NpgsqlCommand($"SELECT count(*) FROM \"{Schema}\".\"{_tableName}\"", conn);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Set_Get_RoundTripsBytes_IncludingLongUnicodeKey()
    {
        await SkipIfNoDatabaseAsync();
        var key = "猫:缓存/测试/keys-are-not-length-limited/" + new string('x', 300);
        var value = RandomNumberGenerator.GetBytes(100_000);

        await _cache.SetAsync(key, value, new DistributedCacheEntryOptions());

        Assert.Equal(value, await _cache.GetAsync(key, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Get_MissingKey_ReturnsNull()
    {
        await SkipIfNoDatabaseAsync();
        Assert.Null(await _cache.GetAsync("nope", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Set_OverwritesPreviousValue()
    {
        await SkipIfNoDatabaseAsync();
        await _cache.SetAsync("k", [1, 2, 3], new DistributedCacheEntryOptions());
        await _cache.SetAsync("k", [9], new DistributedCacheEntryOptions());

        Assert.Equal([9], await _cache.GetAsync("k", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Remove_DeletesRow()
    {
        await SkipIfNoDatabaseAsync();
        await _cache.SetAsync("k", [1], new DistributedCacheEntryOptions());
        await _cache.RemoveAsync("k", TestContext.Current.CancellationToken);

        Assert.Null(await _cache.GetAsync("k", TestContext.Current.CancellationToken));
        Assert.Equal(0, await CountRowsAsync());
    }

    [Fact]
    public async Task AbsoluteExpiration_ExpiresAndIsLazyDeleted()
    {
        await SkipIfNoDatabaseAsync();
        await _cache.SetAsync("k", [1], new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(1) });
        await Delay(1.4);

        Assert.Null(await _cache.GetAsync("k", TestContext.Current.CancellationToken));
        Assert.Equal(0, await CountRowsAsync()); // read lazily deleted the expired row
    }

    [Fact]
    public async Task SlidingExpiration_IsExtendedByReads()
    {
        await SkipIfNoDatabaseAsync();
        await _cache.SetAsync("k", [1], new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromSeconds(2) });
        await Delay(1.5);
        Assert.NotNull(await _cache.GetAsync("k", TestContext.Current.CancellationToken)); // extends to now+2s
        await Delay(1.5); // 3s total since set > 2s original lifetime

        Assert.NotNull(await _cache.GetAsync("k", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SlidingExpiration_ExpiresWithoutReads()
    {
        await SkipIfNoDatabaseAsync();
        await _cache.SetAsync("k", [1], new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromSeconds(1) });
        await Delay(1.4);

        Assert.Null(await _cache.GetAsync("k", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Refresh_ExtendsSlidingWithoutReturningValue()
    {
        await SkipIfNoDatabaseAsync();
        await _cache.SetAsync("k", [1], new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromSeconds(2) });
        await Delay(1.5);
        await _cache.RefreshAsync("k", TestContext.Current.CancellationToken); // extends without a read
        await Delay(1.5);

        Assert.NotNull(await _cache.GetAsync("k", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Sliding_CappedByAbsolute()
    {
        await SkipIfNoDatabaseAsync();
        // Initial lifetime = min(absolute, now+sliding) = 2s. The read at 1.2s would extend to 3.2s
        // via sliding, but the absolute cap pins it at 2.5s.
        await _cache.SetAsync("k", [1], new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(2.5),
            SlidingExpiration = TimeSpan.FromSeconds(2),
        });
        await Delay(1.2);
        Assert.NotNull(await _cache.GetAsync("k", TestContext.Current.CancellationToken));
        await Delay(1.5); // t=2.7s: beyond the 2.5s absolute cap, inside the would-be 3.2s sliding window

        Assert.Null(await _cache.GetAsync("k", TestContext.Current.CancellationToken)); // the absolute cap killed it
    }

    [Fact]
    public async Task UnloggedTable_OptionControlsWalLogging()
    {
        await SkipIfNoDatabaseAsync();
        var unloggedTable = _tableName + "_u";
        var unloggedCache = new NpgsqlCache(Options.Create(new NpgsqlCacheOptions
        {
            ConnectionString = ConnectionString,
            SchemaName = Schema,
            TableName = unloggedTable,
            UseUnloggedTable = true,
        }));
        await unloggedCache.SetAsync("k", [1], new DistributedCacheEntryOptions());
        await _cache.SetAsync("w", [1], new DistributedCacheEntryOptions()); // default logged path

        Assert.Equal("u", await GetRelPersistenceAsync(unloggedTable));
        Assert.Equal("p", await GetRelPersistenceAsync(_tableName)); // warm-up table created with defaults

        async Task<string> GetRelPersistenceAsync(string table)
        {
            await using var conn = new NpgsqlConnection(ConnectionString);
            await conn.OpenAsync(TestContext.Current.CancellationToken);
            await using var cmd = new NpgsqlCommand("""
                SELECT c.relpersistence::text FROM pg_class c
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = $1 AND c.relname = $2
                """, conn);
            cmd.Parameters.AddWithValue(Schema);
            cmd.Parameters.AddWithValue(table);
            return (string?)await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken) ?? "";
        }
    }

    [Fact]
    public async Task BackgroundCleanup_DeletesRowsNobodyReads()
    {
        await SkipIfNoDatabaseAsync();
        // Set then never read: row sits expired. The hosted cleanup must reclaim it.
        await _cache.SetAsync("k", [1], new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(0.5) });
        await Delay(0.8);
        Assert.Equal(1, await CountRowsAsync()); // still there, unread

        var cleanupOptions = new NpgsqlCacheOptions
        {
            ConnectionString = ConnectionString,
            SchemaName = Schema,
            TableName = _tableName,
            CleanupInterval = TimeSpan.FromMilliseconds(400),
        };
        var service = new NpgsqlCacheCleanupService(
            Options.Create(cleanupOptions), NullLogger<NpgsqlCacheCleanupService>.Instance);

        await service.StartAsync(TestContext.Current.CancellationToken);
        await Delay(1.5);
        await service.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, await CountRowsAsync());
    }
}
