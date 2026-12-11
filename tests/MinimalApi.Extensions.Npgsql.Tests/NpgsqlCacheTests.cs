using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace MinimalApi.Extensions.Npgsql.Tests;

using MinimalApi.Extensions.Npgsql.Cache;

public class NpgsqlCacheTests
{
    private const string ConnectionString = "Host=localhost;Database=cache_test;Username=postgres;Password=postgres";

    private static NpgsqlCache CreateCache(Action<NpgsqlCacheOptions>? configure = null)
    {
        var options = new NpgsqlCacheOptions { ConnectionString = ConnectionString };
        configure?.Invoke(options);
        return new NpgsqlCache(Options.Create(options));
    }

    [Fact]
    public void Constructor_InvalidOptions_Throws()
    {
        Assert.Throws<ArgumentException>(() => new NpgsqlCache(Options.Create(new NpgsqlCacheOptions())));
    }

    [Fact]
    public void SyncApis_AllThrowNotSupportedException()
    {
        var cache = CreateCache();

        Assert.Throws<NotSupportedException>(() => cache.Get("k"));
        Assert.Throws<NotSupportedException>(() => cache.Set("k", [1], new DistributedCacheEntryOptions()));
        Assert.Throws<NotSupportedException>(() => cache.Remove("k"));
        Assert.Throws<NotSupportedException>(() => cache.Refresh("k"));
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(1, null, 1.0)]   // AbsoluteExpiration only
    [InlineData(null, 2, 2.0)]   // AbsoluteExpirationRelativeToNow only
    [InlineData(1, 2, 1.0)]      // both -> earlier wins
    [InlineData(2, 1, 1.0)]      // both -> earlier wins (other order)
    public void ResolveAbsoluteExpiration_MergesAbsoluteValues(
        int? absoluteSeconds, int? relativeSeconds, double? expectedSeconds)
    {
        var entryOptions = new DistributedCacheEntryOptions();
        if (absoluteSeconds is not null)
            entryOptions.AbsoluteExpiration = DateTimeOffset.UtcNow.AddSeconds(absoluteSeconds.Value);
        if (relativeSeconds is not null)
            entryOptions.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(relativeSeconds.Value);

        var result = NpgsqlCache.ResolveAbsoluteExpiration(entryOptions);

        if (expectedSeconds is null)
        {
            Assert.Null(result);
        }
        else
        {
            Assert.NotNull(result);
            Assert.True(Math.Abs((result.Value - DateTime.UtcNow).TotalSeconds) <= expectedSeconds.Value + 1);
        }
    }

    [Fact]
    public void AddNpgsqlCache_RegistersDistributedCacheAndCleanupHost()
    {
        var services = new ServiceCollection();

        services.AddNpgsqlCache(ConnectionString);

        var provider = services.BuildServiceProvider();
        var cache = provider.GetRequiredService<IDistributedCache>();
        Assert.IsType<NpgsqlCache>(cache);

        Assert.Contains(services, d =>
            d.ServiceType == typeof(IHostedService) &&
            d.ImplementationType == typeof(NpgsqlCacheCleanupService));
    }

    [Fact]
    public void AddNpgsqlCache_OptionsFlowThroughStandardPipeline_ExternalConfigureIsHonored()
    {
        var services = new ServiceCollection();

        // 用户先自行叠加一份配置（例如来自 IConfiguration 的绑定），应被合并而不是被抢先注册覆盖
        services.AddOptions();
        services.Configure<NpgsqlCacheOptions>(o => o.TableName = "my_entry");
        services.AddNpgsqlCache(ConnectionString);

        var provider = services.BuildServiceProvider();
        var resolved = provider.GetRequiredService<IOptions<NpgsqlCacheOptions>>().Value;

        Assert.Equal("my_entry", resolved.TableName);
        Assert.Equal(ConnectionString, resolved.ConnectionString);
    }

    [Fact]
    public void AddNpgsqlCache_CalledTwice_DoesNotDuplicateCleanupHost()
    {
        var services = new ServiceCollection();

        services.AddNpgsqlCache(ConnectionString);
        services.AddNpgsqlCache(ConnectionString);

        Assert.Single(services, d => d.ServiceType == typeof(IHostedService));
    }

    [Fact]
    public void AddNpgsqlCache_ReplacesExistingDistributedCache()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDistributedCache>(new FakeCache());

        services.AddNpgsqlCache(ConnectionString);

        var provider = services.BuildServiceProvider();
        Assert.IsType<NpgsqlCache>(provider.GetRequiredService<IDistributedCache>());
    }

    [Fact]
    public void AddNpgsqlCache_InvalidOptions_ThrowsOnFirstResolve()
    {
        var services = new ServiceCollection();
        services.AddNpgsqlCache("");
        var provider = services.BuildServiceProvider();

        Assert.Throws<ArgumentException>(() => provider.GetRequiredService<IDistributedCache>());
    }

    [Fact]
    public void AddNpgsqlCache_InvalidOptions_ThrowsAtHostStartupViaCleanupService()
    {
        // 后台清理服务在 host 启动时必然实例化，构造函数校验保证配置错误不拖到第一个请求
        var services = new ServiceCollection();
        services.AddLogging(); // 真实主机自带，裸 ServiceCollection 需手动注册
        services.AddNpgsqlCache("");
        var provider = services.BuildServiceProvider();

        Assert.Throws<ArgumentException>(() =>
        {
            foreach (var _ in provider.GetServices<IHostedService>()) { }
        });
    }

    private sealed class FakeCache : IDistributedCache
    {
        public byte[]? Get(string key) => null;
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult<byte[]?>(null);
        public void Refresh(string key) { }
        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Remove(string key) { }
        public Task RemoveAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) { }
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => Task.CompletedTask;
    }
}
