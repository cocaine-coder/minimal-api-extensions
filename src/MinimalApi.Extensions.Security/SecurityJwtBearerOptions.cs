using Microsoft.IdentityModel.Tokens;
using System.Text;

namespace MinimalApi.Extensions.Security;

public class SecurityJwtBearerOptions
{
    /// <summary>
    /// HMAC-SHA256 要求的最小密钥字节数（32 字节 = 256 bit）。
    /// </summary>
    public const int MinimumSecretKeyBytes = 32;

    public string? Issuer { get; set; }

    public string? Audience { get; set; }

    public required string SecretKey { get; init; }

    /// <summary>
    /// <para>为 true 时，未配置 Issuer 将在启动阶段抛异常。</para>
    /// <para>default: false</para>
    /// </summary>
    public bool RequireIssuer { get; set; }

    /// <summary>
    /// <para>为 true 时，未配置 Audience 将在启动阶段抛异常。</para>
    /// <para>default: false</para>
    /// </summary>
    public bool RequireAudience { get; set; }

    /// <summary>
    /// default: 3600
    /// </summary>
    public int AccessTokenExpirySeconds { get; set; } = 3600;

    /// <summary>
    /// default: 7200
    /// </summary>
    public int RefreshTokenExpirySeconds { get; set; } = 7200;

    /// <summary>
    /// <para>令牌过期后的时钟容忍窗口（秒）。</para>
    /// <para>default: 30</para>
    /// </summary>
    public int ClockSkewSeconds { get; set; } = 30;

    /// <summary>
    /// <para>enable get access_token from request url query param</para>
    /// <para>default: false</para>
    /// example: http://xxx.com?access_token=eyxxxxxxxxx
    /// </summary>
    public bool EnableAccessTokenInUrlQuery { get; set; }

    /// <summary>
    /// <para>get access_token from request url query param</para>
    /// <para>default: access_token</para>
    /// example: http://xxx.com?access_token=eyxxxxxxxxx
    /// </summary>
    public string AccessTokenUrlQueryKey { get; set; } = "access_token";

    /// <summary>
    /// <para>刷新令牌携带的角色 claim，用于刷新端点的授权策略。</para>
    /// <para>default: api_refresh_token</para>
    /// </summary>
    public string RefreshEndpointRole { get; set; } = "api_refresh_token";

    /// <summary>
    /// <para>为 true 时，Bearer 端点要求 token_type == access（防止 refresh token 被当作访问令牌使用）。</para>
    /// <para>default: true</para>
    /// </summary>
    public bool RequireAccessTokenTypeClaim { get; set; } = true;

    /// <summary>
    /// <para>为 true 时，刷新时校验 refresh token 的有效期（防止过期令牌无限续期）。</para>
    /// <para>default: true</para>
    /// </summary>
    public bool ValidateRefreshTokenLifetime { get; set; } = true;

    /// <summary>
    /// <para>为 true 时，允许 access token 调用刷新接口（1.x 兼容开关，生产环境不建议开启）。</para>
    /// <para>default: false</para>
    /// </summary>
    public bool AllowAccessTokenAsRefreshToken { get; set; }

    /// <summary>
    /// <para>单令牌最大字符数，超出直接拒绝。</para>
    /// <para>default: 8192</para>
    /// </summary>
    public int MaxTokenLength { get; set; } = 8192;

    /// <summary>
    /// <para>是否把用户 claims 一并写入 refresh token。</para>
    /// <para>为 true（默认）时，刷新使用无状态模式：直接从 refresh token 还原用户身份。</para>
    /// <para>为 false 时，需注册 <see cref="IRefreshTokenClaimsProvider"/>，由服务端重新加载用户 claims（可即时反映权限变更与吊销）。</para>
    /// </summary>
    public bool EmbedUserClaimsInRefreshToken { get; set; } = true;

    /// <summary>
    /// <para>启动期校验，不通过直接抛 InvalidOperationException。</para>
    /// </summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(SecretKey))
        {
            throw new InvalidOperationException("Jwt:SecretKey 未配置，无法启用 JwtBearer 认证。");
        }

        var secretKeyByteCount = Encoding.UTF8.GetByteCount(SecretKey);
        if (secretKeyByteCount < MinimumSecretKeyBytes)
        {
            throw new InvalidOperationException(
                $"Jwt:SecretKey 长度不足：HMAC-SHA256 至少需要 {MinimumSecretKeyBytes} 字节，当前 {secretKeyByteCount} 字节。");
        }

        if (AccessTokenExpirySeconds <= 0)
        {
            throw new InvalidOperationException("Jwt:AccessTokenExpirySeconds 必须大于 0。");
        }

        if (RefreshTokenExpirySeconds <= 0)
        {
            throw new InvalidOperationException("Jwt:RefreshTokenExpirySeconds 必须大于 0。");
        }

        if (ClockSkewSeconds < 0)
        {
            throw new InvalidOperationException("Jwt:ClockSkewSeconds 不能为负数。");
        }

        if (MaxTokenLength <= 0)
        {
            throw new InvalidOperationException("Jwt:MaxTokenLength 必须大于 0。");
        }

        if (RequireIssuer && string.IsNullOrWhiteSpace(Issuer))
        {
            throw new InvalidOperationException("Jwt:Issuer 未配置，但 Jwt:RequireIssuer = true。");
        }

        if (RequireAudience && string.IsNullOrWhiteSpace(Audience))
        {
            throw new InvalidOperationException("Jwt:Audience 未配置，但 Jwt:RequireAudience = true。");
        }
    }

    /// <summary>
    /// <para>访问令牌校验参数（Bearer 端点使用）。</para>
    /// </summary>
    /// <param name="validateLifetime">
    /// 为 false 时不校验有效期（用于刷新流程中校验“已过期但签名可信”的 access token）。
    /// </param>
    public TokenValidationParameters CreateAccessTokenValidationParameters(bool validateLifetime = true)
        => CreateCore(validateLifetime);

    /// <summary>
    /// <para>刷新令牌校验参数（刷新端点使用）。</para>
    /// </summary>
    /// <param name="validateLifetime">为空时使用 <see cref="ValidateRefreshTokenLifetime"/>。</param>
    public TokenValidationParameters CreateRefreshTokenValidationParameters(bool? validateLifetime = null)
        => CreateCore(validateLifetime ?? ValidateRefreshTokenLifetime);

    /// <summary>
    /// <para>1.x 兼容入口，等价于 <see cref="CreateAccessTokenValidationParameters"/>。</para>
    /// </summary>
    [Obsolete("请改用 CreateAccessTokenValidationParameters / CreateRefreshTokenValidationParameters")]
    public TokenValidationParameters CreateTokenValidationParameters(bool validateLifetime)
        => CreateCore(validateLifetime);

    private TokenValidationParameters CreateCore(bool validateLifetime)
    {
        return new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SecretKey)),

            ValidateLifetime = validateLifetime,
            ClockSkew = TimeSpan.FromSeconds(ClockSkewSeconds),

            ValidateIssuer = !string.IsNullOrWhiteSpace(Issuer),
            ValidIssuer = Issuer,

            ValidateAudience = !string.IsNullOrWhiteSpace(Audience),
            ValidAudience = Audience,

            RequireSignedTokens = true,
            RequireExpirationTime = true
        };
    }
}
