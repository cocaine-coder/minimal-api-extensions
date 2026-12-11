using Microsoft.Extensions.Caching.Hybrid;
// using MinimalApi.Extensions.Npgsql.Cache;

namespace MinimalApi.Template.Infrastructure;

public static class HybridCacheExtensions
{
    public static IServiceCollection AddHybridCacheFromConfiguration(this IServiceCollection services, IConfiguration configuration)
    {
        // 混合缓存：L1 内存 + 可选 L2 分布式，Cache:Provider = memory | redis | garnet | pgsql
        // redis 与 garnet 同为 RESP 协议，共用 StackExchange.Redis 客户端，仅连接串不同
        services
            .AddHybridCache(options =>
            {
                options.DefaultEntryOptions = new HybridCacheEntryOptions
                {
                    Expiration = TimeSpan.FromMinutes(10),
                    LocalCacheExpiration = TimeSpan.FromSeconds(30)
                };
            })
            // 缓存序列化复用 IOptions<JsonOptions>（与 HTTP 输出同一份配置，兼容 AOT 源生成上下文）
            .AddSerializerFactory<JsonHybridCacheSerializerFactory>();

        var cacheProvider = configuration.GetValue("Cache:Provider", "memory");
        if (
            cacheProvider.Equals("redis", StringComparison.OrdinalIgnoreCase)
            || cacheProvider.Equals("garnet", StringComparison.OrdinalIgnoreCase)
        )
        {
            services.AddStackExchangeRedisCache(options =>
            {
                options.Configuration = configuration["Cache:ConnectionString"] ?? "localhost:6379";
                options.InstanceName = configuration["Cache:InstanceName"] ?? "minimalapi_";
            });
        }
        else if (cacheProvider.Equals("pgsql", StringComparison.OrdinalIgnoreCase))
        {
            // 用 PostgreSQL 当 Redis 用（IDistributedCache 实现，仅异步 API）；
            // 表结构自动创建，过期行由内置后台服务清理
            // services.AddNpgsqlCache(configuration["Cache:ConnectionString"] ?? "Host=localhost;Database=postgres;Username=postgres");
        }
        return services;
    }
}