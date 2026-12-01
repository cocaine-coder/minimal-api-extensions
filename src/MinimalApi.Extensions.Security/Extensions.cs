using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MinimalApi.Extensions.Security;

public static class JwtBearerExtensions
{
    public static IServiceCollection AddJwtBearer(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<JwtBearerOptions>? jwtBearerOptionsAction = default,
        Action<AuthorizationOptions>? authorizationOptionsAction = default)
    {
        var options = configuration.Get<SecurityJwtBearerOptions>();
        if(options == null)
        {
            throw new InvalidOperationException(
                "未找到 Jwt 配置节。请确认配置中存在类似 \"Jwt\": { \"SecretKey\": \"...\" }，并通过 GetSection(\"Jwt\") 传入。");
        }

        return AddJwtBearer(services, options, jwtBearerOptionsAction, authorizationOptionsAction);
    }

    /// <summary>
    /// <a href="https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/minimal-apis/security?view=aspnetcore-9.0">配置文档</a>
    /// </summary>
    /// <param name="services"></param>
    /// <param name="options"></param>
    /// <param name="jwtBearerOptionsAction"></param>
    /// <param name="authorizationOptionsAction"></param>
    /// <returns></returns>
    public static IServiceCollection AddJwtBearer(
        this IServiceCollection services,
        SecurityJwtBearerOptions options,
        Action<JwtBearerOptions>? jwtBearerOptionsAction = default,
        Action<AuthorizationOptions>? authorizationOptionsAction = default)
    {
        options.Validate();

        services.AddLogging();

        services.AddAuthentication(authOptions =>
        {
            authOptions.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            authOptions.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        }).AddJwtBearer(o =>
        {
            o.TokenValidationParameters = options.CreateAccessTokenValidationParameters();
            o.SaveToken = false;

            // 先让使用者覆盖，再叠加库的安全校验，避免安全校验被整体覆盖
            jwtBearerOptionsAction?.Invoke(o);

            var userEvents = o.Events ?? new JwtBearerEvents();

            o.Events = new JwtBearerEvents()
            {
                OnMessageReceived = async context =>
                {
                    if (userEvents.OnMessageReceived is not null)
                    {
                        await userEvents.OnMessageReceived(context);
                    }

                    if (context.Result is not null)
                    {
                        return;
                    }

                    if (!options.EnableAccessTokenInUrlQuery)
                    {
                        return;
                    }

                    // 已有 Authorization 头时不再用 url query 覆盖
                    if (!string.IsNullOrEmpty(context.Request.Headers.Authorization))
                    {
                        return;
                    }

                    var accessToken = context.Request.Query[options.AccessTokenUrlQueryKey].ToString();
                    if (string.IsNullOrEmpty(accessToken))
                    {
                        return;
                    }

                    if (accessToken.Length > options.MaxTokenLength)
                    {
                        context.Fail("url 中的 access token 超出长度上限。");
                        return;
                    }

                    // jwt 必须是三段
                    if (accessToken.Count(c => c == '.') != 2)
                    {
                        context.Fail("url 中的 access token 格式非法。");
                        return;
                    }

                    context.Token = accessToken;
                },

                OnTokenValidated = async context =>
                {
                    if (userEvents.OnTokenValidated is not null)
                    {
                        await userEvents.OnTokenValidated(context);
                    }

                    if (context.Result is not null && !context.Result.Succeeded)
                    {
                        return;
                    }

                    if (!options.RequireAccessTokenTypeClaim)
                    {
                        return;
                    }

                    if (!SecurityTokenTypeValidator.IsAccessToken(context.Principal))
                    {
                        context.Fail("该令牌不是访问令牌（token_type != access）。");
                    }
                }
            };
        });

        if (authorizationOptionsAction is not null)
        {
            services.AddAuthorization(authorizationOptionsAction);
        }
        else
        {
            services.AddAuthorization();
        }

        services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.TypeInfoResolverChain.Insert(0, SecurityJsonSerializerContext.Default);
        });

        services.AddSingleton(options);
        services.AddSingleton<SecurityJwtTokenService>(sp => new SecurityJwtTokenService(
            options,
            sp.GetService<Microsoft.Extensions.Logging.ILogger<SecurityJwtTokenService>>(),
            sp.GetService<ISecurityTokenValidator>(),
            sp.GetService<IRefreshTokenClaimsProvider>()));
        services.AddHostedService<SecurityJwtBearerStartupValidator>();

        return services;
    }
}

/// <summary>
/// <para>启动时输出 JwtBearer 的安全告警（配置缺失、url 传 token 等）。</para>
/// </summary>
internal sealed class SecurityJwtBearerStartupValidator(
    SecurityJwtBearerOptions options,
    ILogger<SecurityJwtBearerStartupValidator> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Issuer))
        {
            logger.LogWarning(
                "Jwt:Issuer 未配置，令牌签发方不会被校验。生产环境建议配置 Jwt:RequireIssuer = true。");
        }

        if (string.IsNullOrWhiteSpace(options.Audience))
        {
            logger.LogWarning(
                "Jwt:Audience 未配置，令牌受众不会被校验。生产环境建议配置 Jwt:RequireAudience = true。");
        }

        if (options.EnableAccessTokenInUrlQuery)
        {
            logger.LogWarning(
                "Jwt:EnableAccessTokenInUrlQuery 已开启，访问令牌会出现在 url 中（访问日志 / Referer / 浏览器历史均会泄漏）。");
        }

        if (options.RefreshTokenExpirySeconds <= options.AccessTokenExpirySeconds)
        {
            logger.LogWarning(
                "Jwt:RefreshTokenExpirySeconds 不大于 Jwt:AccessTokenExpirySeconds，刷新令牌将失去意义。");
        }

        if (!options.ValidateRefreshTokenLifetime)
        {
            logger.LogWarning(
                "Jwt:ValidateRefreshTokenLifetime = false，过期的刷新令牌仍可续期（仅建议在迁移期使用）。");
        }

        if (options.AllowAccessTokenAsRefreshToken)
        {
            logger.LogWarning(
                "Jwt:AllowAccessTokenAsRefreshToken = true，访问令牌可用于换取新令牌（仅建议在迁移期使用）。");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
