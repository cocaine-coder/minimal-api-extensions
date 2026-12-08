using Microsoft.Extensions.Caching.Hybrid;
using MinimalApi.Extensions.HttpResults;

namespace MinimalApi.Template.Endpoints;

public static class CacheEndpoints
{
    public static IEndpointRouteBuilder MapCacheEndpoints(this IEndpointRouteBuilder builder)
    {
        var g = builder.MapGroup("cache");
        g.MapGet("demo", Demo);
        g.MapPost("invalidate", Invalidate);
        return builder;
    }

    // 模拟昂贵操作：命中缓存直接返回；未命中执行工厂并写入 L1/L2。
    // 重复调用返回同一个 GeneratedAt，说明命中缓存而非重新生成
    private static async Task<Custom200OkResult<DemoCacheEntry>> Demo(HybridCache cache)
    {
        var entry = await cache.GetOrCreateAsync(
            "cache:demo",
            static _ => ValueTask.FromResult(new DemoCacheEntry(DateTimeOffset.Now, "expensive-result")),
            tags: ["demo"]
        );
        return TypedResults.Extensions.Ok(entry);
    }

    // 按标签失效（当前进程 L1 + L2；多实例部署时其他实例的 L1 需等本地过期）
    private static async Task<IResult> Invalidate(HybridCache cache)
    {
        await cache.RemoveByTagAsync("demo");
        return TypedResults.Extensions.Ok("invalidated");
    }
}

public record DemoCacheEntry(DateTimeOffset GeneratedAt, string Data);
