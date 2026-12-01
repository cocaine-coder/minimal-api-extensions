using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using MinimalApi.Extensions.Security.Models;

namespace MinimalApi.Extensions.Security;

public class SecurityJwtTokenService(
    SecurityJwtBearerOptions options,
    ILogger<SecurityJwtTokenService>? logger = null,
    ISecurityTokenValidator? tokenValidator = null,
    IRefreshTokenClaimsProvider? refreshClaimsProvider = null)
{
    /// <summary>
    /// 不允许出现在业务 claim 中的保留类型（避免刷新时污染新令牌）。
    /// </summary>
    private static readonly HashSet<string> ReservedClaimTypes = new(StringComparer.Ordinal)
    {
        JwtRegisteredClaimNames.Exp,
        JwtRegisteredClaimNames.Iat,
        JwtRegisteredClaimNames.Nbf,
        JwtRegisteredClaimNames.Iss,
        JwtRegisteredClaimNames.Aud,
        JwtRegisteredClaimNames.Jti,
        SecurityTokenTypes.TokenTypeClaim
    };

    public JwtTokenResponse GenerateToken(IEnumerable<Claim>? claims = default)
    {
        var businessClaims = SanitizeClaims(claims).ToList();

        var now = DateTime.UtcNow;
        var accessTokenExpiries = now.AddSeconds(options.AccessTokenExpirySeconds);
        var refreshTokenExpiries = now.AddSeconds(options.RefreshTokenExpirySeconds);

        var jwtSecurityTokenHandler = new JwtSecurityTokenHandler();
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SecretKey));
        var signingCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        // 会话 id：用于按会话吊销（同一登录周期内 access/refresh 共用）
        var sessionId = businessClaims
            .FirstOrDefault(c => c.Type == JwtRegisteredClaimNames.Sid)?.Value
            ?? Guid.NewGuid().ToString("N");

        var accessClaims = businessClaims
            .Append(new Claim(SecurityTokenTypes.TokenTypeClaim, SecurityTokenTypes.Access))
            .Append(new Claim(JwtRegisteredClaimNames.Sid, sessionId))
            .Append(new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")))
            .ToList();

        var refreshClaims = new List<Claim>
        {
            new(SecurityTokenTypes.TokenTypeClaim, SecurityTokenTypes.Refresh),
            new(ClaimTypes.Role, options.RefreshEndpointRole),
            new(JwtRegisteredClaimNames.Sid, sessionId),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };

        // 无状态模式下，把业务 claim 一并放进 refresh token，刷新时才能还原身份
        if (options.EmbedUserClaimsInRefreshToken)
        {
            refreshClaims.AddRange(businessClaims);
        }

        var accessToken = new JwtSecurityToken(
            options.Issuer,
            options.Audience,
            accessClaims,
            now,
            accessTokenExpiries,
            signingCredentials
        );

        var refreshToken = new JwtSecurityToken(
            options.Issuer,
            options.Audience,
            refreshClaims,
            now,
            refreshTokenExpiries,
            signingCredentials
        );

        return new JwtTokenResponse()
        {
            AccessToken = jwtSecurityTokenHandler.WriteToken(accessToken),
            RefreshToken = jwtSecurityTokenHandler.WriteToken(refreshToken),
            AccessTokenExpiries = DateTime.SpecifyKind(accessTokenExpiries, DateTimeKind.Utc),
            RefreshTokenExpiries = DateTime.SpecifyKind(refreshTokenExpiries, DateTimeKind.Utc),
            AccessTokenExpiresAt = new DateTimeOffset(accessTokenExpiries),
            RefreshTokenExpiresAt = new DateTimeOffset(refreshTokenExpiries)
        };
    }

    /// <summary>
    /// <para>校验并刷新 refresh token。</para>
    /// <para>失败时抛出 <see cref="SecurityTokenRefreshException"/>，可通过 <see cref="SecurityTokenRefreshException.Failure"/> 区分原因。</para>
    /// </summary>
    /// <exception cref="SecurityTokenRefreshException">刷新失败。</exception>
    public JwtTokenResponse RefreshToken<T>(T request)
        where T : RefreshTokenRequest
    {
        var rawToken = request?.RefreshToken;

        if (rawToken is null || string.IsNullOrWhiteSpace(rawToken))
        {
            throw Failure(SecurityTokenRefreshFailure.Malformed, "刷新令牌为空。");
        }

        if (rawToken.Length > options.MaxTokenLength)
        {
            throw Failure(SecurityTokenRefreshFailure.Malformed, "刷新令牌超出长度上限。");
        }

        var jwtSecurityTokenHandler = new JwtSecurityTokenHandler();

        if (!jwtSecurityTokenHandler.CanReadToken(rawToken))
        {
            throw Failure(SecurityTokenRefreshFailure.Malformed, "刷新令牌格式非法。");
        }

        SecurityToken? validatedToken;
        try
        {
            jwtSecurityTokenHandler.ValidateToken(
                rawToken,
                options.CreateRefreshTokenValidationParameters(),
                out validatedToken
            );
        }
        catch (SecurityTokenExpiredException)
        {
            throw Failure(SecurityTokenRefreshFailure.Expired, "刷新令牌已过期。");
        }
        catch (SecurityTokenException)
        {
            throw Failure(SecurityTokenRefreshFailure.InvalidSignature, "刷新令牌签名校验失败。");
        }

        if (validatedToken is not JwtSecurityToken jwtSecurityToken)
        {
            throw Failure(SecurityTokenRefreshFailure.Malformed, "刷新令牌解析失败。");
        }

        // 令牌种类必须为 refresh（防止 access token 换取新令牌）
        var tokenType = jwtSecurityToken.Claims
            .FirstOrDefault(c => c.Type == SecurityTokenTypes.TokenTypeClaim)?.Value;

        if (!options.AllowAccessTokenAsRefreshToken
            && !string.Equals(tokenType, SecurityTokenTypes.Refresh, StringComparison.Ordinal))
        {
            throw Failure(SecurityTokenRefreshFailure.WrongTokenType, "该令牌不是刷新令牌。");
        }

        // 刷新令牌必须携带刷新角色
        var hasRefreshRole = jwtSecurityToken.Claims
            .Where(c => c.Type == ClaimTypes.Role)
            .Any(c => string.Equals(c.Value, options.RefreshEndpointRole, StringComparison.Ordinal));

        if (!hasRefreshRole)
        {
            throw Failure(SecurityTokenRefreshFailure.WrongRole, "刷新令牌缺少刷新角色。");
        }

        var refreshPrincipal = new ClaimsPrincipal(new ClaimsIdentity(jwtSecurityToken.Claims));

        // 服务端吊销校验（会话已注销 / 用户被禁用 / 黑名单）
        if (tokenValidator is not null && !tokenValidator.IsTokenValid(refreshPrincipal))
        {
            throw Failure(SecurityTokenRefreshFailure.Revoked, "刷新令牌已被吊销。");
        }

        var refreshSessionId = jwtSecurityToken.Claims
            .FirstOrDefault(c => c.Type == JwtRegisteredClaimNames.Sid)?.Value;

        List<Claim> businessClaims;

        // 1) 请求携带了 access token：从其中读取用户身份（签名可信即可，允许已过期）
        var providedAccessToken = request?.AccessToken;
        if (!string.IsNullOrWhiteSpace(providedAccessToken))
        {
            businessClaims = ReadIdentityFromAccessToken(providedAccessToken, refreshSessionId);
        }
        // 2) 有状态模式：从数据源重新获取当前用户的 claims
        else if (refreshClaimsProvider is not null)
        {
            var providedClaims = refreshClaimsProvider.GetClaims(refreshPrincipal);
            if (providedClaims is null)
            {
                throw Failure(SecurityTokenRefreshFailure.Revoked, "会话已失效，拒绝刷新。");
            }

            businessClaims = SanitizeClaims(providedClaims).ToList();
        }
        // 3) 无状态模式：从 refresh token 还原业务 claim（过滤保留类型与刷新角色）
        else
        {
            businessClaims = jwtSecurityToken.Claims
                .Where(c => !ReservedClaimTypes.Contains(c.Type))
                .Where(c => !(c.Type == ClaimTypes.Role
                              && string.Equals(c.Value, options.RefreshEndpointRole, StringComparison.Ordinal)))
                .Select(c => new Claim(c.Type, c.Value, c.ValueType))
                .ToList();
        }

        // 保持同一个会话 id，便于按会话吊销
        if (!string.IsNullOrEmpty(refreshSessionId))
        {
            businessClaims.RemoveAll(c => c.Type == JwtRegisteredClaimNames.Sid);
            businessClaims.Add(new Claim(JwtRegisteredClaimNames.Sid, refreshSessionId));
        }

        return GenerateToken(businessClaims);
    }

    /// <summary>
    /// <para>从请求携带的 access token 中读取用户身份。</para>
    /// <para>校验签名/签发方/受众（允许已过期，因为刷新时 access token 往往刚好过期），</para>
    /// <para>并要求与 refresh token 属于同一会话（sid 一致），防止跨会话拼接提权。</para>
    /// </summary>
    private List<Claim> ReadIdentityFromAccessToken(string rawAccessToken, string? refreshSessionId)
    {
        if (rawAccessToken.Length > options.MaxTokenLength)
        {
            throw Failure(SecurityTokenRefreshFailure.Malformed, "access token 超出长度上限。");
        }

        var handler = new JwtSecurityTokenHandler();

        if (!handler.CanReadToken(rawAccessToken))
        {
            throw Failure(SecurityTokenRefreshFailure.Malformed, "access token 格式非法。");
        }

        SecurityToken? validatedToken;
        try
        {
            // 只验签，不校验有效期
            handler.ValidateToken(
                rawAccessToken,
                options.CreateAccessTokenValidationParameters(validateLifetime: false),
                out validatedToken);
        }
        catch (SecurityTokenException)
        {
            throw Failure(SecurityTokenRefreshFailure.InvalidSignature, "access token 签名校验失败。");
        }

        if (validatedToken is not JwtSecurityToken jwtSecurityToken)
        {
            throw Failure(SecurityTokenRefreshFailure.Malformed, "access token 解析失败。");
        }

        var tokenType = jwtSecurityToken.Claims
            .FirstOrDefault(c => c.Type == SecurityTokenTypes.TokenTypeClaim)?.Value;

        if (!string.Equals(tokenType, SecurityTokenTypes.Access, StringComparison.Ordinal))
        {
            throw Failure(SecurityTokenRefreshFailure.WrongTokenType, "该令牌不是访问令牌。");
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(jwtSecurityToken.Claims));

        if (tokenValidator is not null && !tokenValidator.IsTokenValid(principal))
        {
            throw Failure(SecurityTokenRefreshFailure.Revoked, "access token 已被吊销。");
        }

        // 会话绑定：access token 必须与 refresh token 同源
        var accessSessionId = jwtSecurityToken.Claims
            .FirstOrDefault(c => c.Type == JwtRegisteredClaimNames.Sid)?.Value;

        if (!string.IsNullOrEmpty(refreshSessionId)
            && !string.IsNullOrEmpty(accessSessionId)
            && !string.Equals(refreshSessionId, accessSessionId, StringComparison.Ordinal))
        {
            throw Failure(SecurityTokenRefreshFailure.SessionMismatch, "access token 与 refresh token 不属于同一会话。");
        }

        return jwtSecurityToken.Claims
            .Where(c => !ReservedClaimTypes.Contains(c.Type))
            .Select(c => new Claim(c.Type, c.Value, c.ValueType))
            .ToList();
    }

    /// <summary>
    /// <para>1.x 兼容入口：刷新失败时返回 false，而不是抛出异常。</para>
    /// </summary>
    public bool TryRefreshToken<T>(T request, out JwtTokenResponse? response)
        where T : RefreshTokenRequest
    {
        try
        {
            response = RefreshToken(request);
            return true;
        }
        catch (SecurityTokenRefreshException)
        {
            response = null;
            return false;
        }
    }

    private static IEnumerable<Claim> SanitizeClaims(IEnumerable<Claim>? claims)
    {
        return (claims ?? Enumerable.Empty<Claim>())
            .Where(c => !ReservedClaimTypes.Contains(c.Type))
            .Select(c => new Claim(c.Type, c.Value, c.ValueType));
    }

    private SecurityTokenRefreshException Failure(SecurityTokenRefreshFailure failure, string message)
    {
        logger?.LogWarning("JWT 刷新失败：{Failure} - {Message}", failure, message);
        return new SecurityTokenRefreshException(failure, message);
    }
}
