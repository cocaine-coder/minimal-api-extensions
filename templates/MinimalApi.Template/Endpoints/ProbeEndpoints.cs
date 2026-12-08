using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace MinimalApi.Template.Endpoints;

public static class ProbeEndpoints
{
    public static IEndpointRouteBuilder MapProbeEndpoints(this IEndpointRouteBuilder builder)
    {
        // liveness：进程活着即通过，不带依赖检查；ready：包含数据库等带 "ready" 标签的检查
        builder.MapHealthChecks(
            "/api/v1/health/live",
            new HealthCheckOptions { Predicate = r => !r.Tags.Contains("ready") }
        );
        builder.MapHealthChecks(
            "/api/v1/health/ready",
            new HealthCheckOptions { Predicate = r => r.Tags.Contains("ready") }
        );
        return builder;
    }
}
