using MinimalApi.Extensions.HttpResults;
using MinimalApi.Template.Infrastructure;

namespace MinimalApi.Template.Endpoints;

public static class JobsEndpoints
{
    public static IEndpointRouteBuilder MapJobsEndpoints(this IEndpointRouteBuilder builder)
    {
        var g = builder.MapGroup("jobs");
        g.MapPost("ping", Ping);
        return builder;
    }

    // 入队即返回，PingWorker 异步消费（日志可见 "后台作业处理: ..."）
    private static async Task<IResult> Ping(
        PingQueue queue,
        string message,
        CancellationToken cancellationToken
    )
    {
        await queue.EnqueueAsync(message, cancellationToken);
        return TypedResults.Extensions.Ok("queued");
    }
}
