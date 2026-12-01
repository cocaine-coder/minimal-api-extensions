namespace MinimalApi.Extensions.Security.Models;

public class RefreshTokenRequest
{
    /// <summary>
    /// <para>刷新令牌（必填），用于校验会话与刷新资格。</para>
    /// </summary>
    public required string RefreshToken { get; init; }

    /// <summary>
    /// <para>可选：同时携带当前 access token，用于从中读取用户身份信息。</para>
    /// <para>该令牌会做签名校验（允许已过期），且必须与 refresh token 属于同一会话（sid 一致）。</para>
    /// <para>不携带时：优先使用 <c>IRefreshTokenClaimsProvider</c> 重新加载身份，否则回退到 refresh token 内嵌的 claims。</para>
    /// </summary>
    public string? AccessToken { get; init; }
}
