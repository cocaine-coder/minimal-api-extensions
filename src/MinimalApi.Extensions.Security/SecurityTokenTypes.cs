using System.Security.Claims;

namespace MinimalApi.Extensions.Security;

/// <summary>
/// 令牌种类相关常量。
/// </summary>
public static class SecurityTokenTypes
{
    /// <summary>
    /// 承载令牌种类的 claim 名。
    /// </summary>
    public const string TokenTypeClaim = "token_type";

    /// <summary>
    /// 访问令牌。
    /// </summary>
    public const string Access = "access";

    /// <summary>
    /// 刷新令牌。
    /// </summary>
    public const string Refresh = "refresh";
}

/// <summary>
/// <para>令牌种类校验工具，可用于自定义认证管道。</para>
/// </summary>
public static class SecurityTokenTypeValidator
{
    /// <summary>
    /// <para>判断是否为访问令牌（token_type == access）。</para>
    /// </summary>
    public static bool IsAccessToken(ClaimsPrincipal? principal)
        => HasType(principal, SecurityTokenTypes.Access);

    /// <summary>
    /// <para>判断是否为刷新令牌（token_type == refresh）。</para>
    /// </summary>
    public static bool IsRefreshToken(ClaimsPrincipal? principal)
        => HasType(principal, SecurityTokenTypes.Refresh);

    private static bool HasType(ClaimsPrincipal? principal, string expectedType)
    {
        var tokenType = principal?.FindFirst(SecurityTokenTypes.TokenTypeClaim)?.Value;
        return string.Equals(tokenType, expectedType, StringComparison.Ordinal);
    }
}

/// <summary>
/// <para>刷新令牌失败原因，便于调用方映射 HTTP 状态码。</para>
/// </summary>
public enum SecurityTokenRefreshFailure
{
    /// <summary>
    /// 令牌为空、格式非法或超过长度上限。
    /// </summary>
    Malformed,

    /// <summary>
    /// 签名校验失败（密钥不匹配、被篡改）。
    /// </summary>
    InvalidSignature,

    /// <summary>
    /// 令牌已过期。
    /// </summary>
    Expired,

    /// <summary>
    /// 令牌种类不符（例如用 access token 调用刷新接口）。
    /// </summary>
    WrongTokenType,

    /// <summary>
    /// 缺少刷新端点所需的角色。
    /// </summary>
    WrongRole,

    /// <summary>
    /// 令牌已被吊销（需要外部存储支持）。
    /// </summary>
    Revoked,

    /// <summary>
    /// access token 与 refresh token 不属于同一会话（sid 不一致）。
    /// </summary>
    SessionMismatch
}

/// <summary>
/// <para>刷新令牌失败时抛出的异常。</para>
/// </summary>
public sealed class SecurityTokenRefreshException(SecurityTokenRefreshFailure failure, string message) : Exception(message)
{


    /// <summary>
    /// 失败原因。
    /// </summary>
    public SecurityTokenRefreshFailure Failure { get; } = failure;
}

/// <summary>
/// <para>令牌校验扩展点（用于实现服务端吊销 / 版本控制）。</para>
/// <para>未注册时不做任何额外校验。</para>
/// </summary>
public interface ISecurityTokenValidator
{
    /// <summary>
    /// <para>校验令牌是否仍然有效（是否已被吊销、版本是否过期、会话是否注销等）。</para>
    /// <para>返回 false 表示拒绝该令牌。</para>
    /// </summary>
    /// <param name="principal">已通过签名/有效期校验的令牌主体。</param>
    bool IsTokenValid(ClaimsPrincipal principal);
}

/// <summary>
/// <para>刷新时重新获取用户 claims 的扩展点（有状态模式）。</para>
/// <para>未注册时，沿用 refresh token / access token 中携带的 claims（无状态模式）。</para>
/// </summary>
public interface IRefreshTokenClaimsProvider
{
    /// <summary>
    /// <para>根据 refresh token 的主体，重新获取当前用户的 claims。</para>
    /// <para>返回 null 表示拒绝刷新（例如会话已注销、用户被禁用、refresh token 已吊销）。</para>
    /// </summary>
    /// <param name="refreshPrincipal">refresh token 的主体。</param>
    IEnumerable<Claim>? GetClaims(ClaimsPrincipal refreshPrincipal);
}
