using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace MinimalApi.Template.Infrastructure;

public static class OpenTelemetry
{
    public static IServiceCollection AddOpenTelemetryFromConfiguration(this IServiceCollection services, IConfiguration configuration)
    {
        // OpenTelemetry 链路 + 指标：OtlpEndpoint 为空时仅收集不导出（避免无 collector 时噪音）
        if (configuration.GetValue("OpenTelemetry:Enabled", true))
        {
            var otlpEndpoint = configuration["OpenTelemetry:OtlpEndpoint"];
            services.AddOpenTelemetry()
                .ConfigureResource(r =>
                    r.AddService(
                        configuration["OpenTelemetry:ServiceName"] ?? "MinimalApi.Template"
                    )
                )
                .WithTracing(tracing =>
                {
                    tracing.AddAspNetCoreInstrumentation();
                    if (!string.IsNullOrWhiteSpace(otlpEndpoint))
                    {
                        tracing.AddOtlpExporter(o => o.Endpoint = new Uri(otlpEndpoint));
                    }
                })
                .WithMetrics(metrics =>
                {
                    metrics.AddAspNetCoreInstrumentation();
                    if (!string.IsNullOrWhiteSpace(otlpEndpoint))
                    {
                        metrics.AddOtlpExporter(o => o.Endpoint = new Uri(otlpEndpoint));
                    }
                });
        }

        return services;
    }
}