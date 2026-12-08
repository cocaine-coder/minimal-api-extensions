

namespace MinimalApi.Template.Infrastructure;


public static class Cors
{
    public static IServiceCollection AddDefaultPolicyFromConfiguration(this IServiceCollection services, IConfiguration configuration)
    {
        // CORS 默认策略：appsettings 的 Cors:AllowedOrigins，"*" 为全允许，否则按列表允许并支持凭据
        var corsOrigins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        services.AddCors(
            options =>
                options.AddDefaultPolicy(
                    policy =>
                    {
                        if (corsOrigins.Contains("*"))
                        {
                            policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
                        }
                        else
                        {
                            policy
                                .WithOrigins(corsOrigins)
                                .AllowAnyHeader()
                                .AllowAnyMethod()
                                .AllowCredentials();
                        }
                    }
                )
        );
        return services;
    }
}