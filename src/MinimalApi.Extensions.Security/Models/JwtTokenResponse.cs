namespace MinimalApi.Extensions.Security.Models;

public class JwtTokenResponse
{
    public required string AccessToken { get; init; }

    public required string RefreshToken { get; init; }

    /// <summary>
    /// <para>访问令牌过期时间（UTC，Kind = Utc）。</para>
    /// </summary>
    public DateTime AccessTokenExpiries { get; init; }

    /// <summary>
    /// <para>刷新令牌过期时间（UTC，Kind = Utc）。</para>
    /// </summary>
    public DateTime RefreshTokenExpiries { get; init; }

    /// <summary>
    /// <para>访问令牌过期时间（含时区偏移，推荐客户端使用）。</para>
    /// </summary>
    public DateTimeOffset AccessTokenExpiresAt { get; init; }

    /// <summary>
    /// <para>刷新令牌过期时间（含时区偏移，推荐客户端使用）。</para>
    /// </summary>
    public DateTimeOffset RefreshTokenExpiresAt { get; init; }

    /// <summary>
    /// <para>令牌类型，固定为 Bearer。</para>
    /// </summary>
    public string TokenType { get; init; } = "Bearer";
}
