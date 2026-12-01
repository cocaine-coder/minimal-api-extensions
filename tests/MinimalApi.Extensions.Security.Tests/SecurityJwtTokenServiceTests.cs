using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;
using MinimalApi.Extensions.Security.Models;
using Xunit;

namespace MinimalApi.Extensions.Security.Tests;

public class SecurityJwtTokenServiceTests
{
    private const string SecretKey = "forbidden_watch_123123asdfasfsafsadfsfsa";

    private static SecurityJwtBearerOptions CreateOptions() => new()
    {
        SecretKey = SecretKey,
        Issuer = "test-issuer",
        Audience = "test-audience",
        AccessTokenExpirySeconds = 3600,
        RefreshTokenExpirySeconds = 7200
    };

    private static SecurityJwtTokenService CreateService(SecurityJwtBearerOptions? options = null)
        => new(options ?? CreateOptions());

    [Fact]
    public void GenerateToken_ShouldContainTokenTypeClaims()
    {
        var service = CreateService();
        var response = service.GenerateToken([new Claim(ClaimTypes.NameIdentifier, "u_1")]);

        var accessToken = new JwtSecurityTokenHandler().ReadJwtToken(response.AccessToken);
        var refreshToken = new JwtSecurityTokenHandler().ReadJwtToken(response.RefreshToken);

        Assert.Equal(SecurityTokenTypes.Access, accessToken.Claims.First(c => c.Type == SecurityTokenTypes.TokenTypeClaim).Value);
        Assert.Equal(SecurityTokenTypes.Refresh, refreshToken.Claims.First(c => c.Type == SecurityTokenTypes.TokenTypeClaim).Value);
    }

    [Fact]
    public void GenerateToken_ShouldUseUtc()
    {
        var response = CreateService().GenerateToken();

        Assert.Equal(DateTimeKind.Utc, response.AccessTokenExpiries.Kind);
        Assert.Equal(DateTimeKind.Utc, response.RefreshTokenExpiries.Kind);
        Assert.InRange(
            response.AccessTokenExpiresAt - DateTimeOffset.UtcNow,
            TimeSpan.FromSeconds(3595),
            TimeSpan.FromSeconds(3605));
    }

    [Fact]
    public void RefreshToken_WithAccessToken_ShouldThrowWrongTokenType()
    {
        var service = CreateService();
        var response = service.GenerateToken([new Claim(ClaimTypes.NameIdentifier, "u_1")]);

        var exception = Assert.Throws<SecurityTokenRefreshException>(() =>
            service.RefreshToken(new RefreshTokenRequest { RefreshToken = response.AccessToken }));

        Assert.Equal(SecurityTokenRefreshFailure.WrongTokenType, exception.Failure);
    }

    [Fact]
    public void RefreshToken_WithExpiredRefreshToken_ShouldThrowExpired()
    {
        var options = CreateOptions();
        var service = CreateService(options);

        var key = new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(SecretKey));
        var expired = new JwtSecurityToken(
            options.Issuer,
            options.Audience,
            [
                new Claim(SecurityTokenTypes.TokenTypeClaim, SecurityTokenTypes.Refresh),
                new Claim(ClaimTypes.Role, options.RefreshEndpointRole),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
            ],
            DateTime.UtcNow.AddHours(-5),
            DateTime.UtcNow.AddHours(-4),
            new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        var rawToken = new JwtSecurityTokenHandler().WriteToken(expired);

        var exception = Assert.Throws<SecurityTokenRefreshException>(() =>
            service.RefreshToken(new RefreshTokenRequest { RefreshToken = rawToken }));

        Assert.Equal(SecurityTokenRefreshFailure.Expired, exception.Failure);
    }

    [Fact]
    public void RefreshToken_WithTamperedToken_ShouldThrowInvalidSignature()
    {
        var service = CreateService();
        var response = service.GenerateToken();

        var tampered = response.RefreshToken[..^2] + (response.RefreshToken.EndsWith("AA", StringComparison.Ordinal) ? "BB" : "AA");

        var exception = Assert.Throws<SecurityTokenRefreshException>(() =>
            service.RefreshToken(new RefreshTokenRequest { RefreshToken = tampered }));

        Assert.Equal(SecurityTokenRefreshFailure.InvalidSignature, exception.Failure);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-jwt")]
    public void RefreshToken_WithMalformedToken_ShouldThrowMalformed(string token)
    {
        var exception = Assert.Throws<SecurityTokenRefreshException>(() =>
            CreateService().RefreshToken(new RefreshTokenRequest { RefreshToken = token }));

        Assert.Equal(SecurityTokenRefreshFailure.Malformed, exception.Failure);
    }

    [Fact]
    public void RefreshToken_WithRefreshToken_ShouldReturnNewTokens()
    {
        var service = CreateService();
        var response = service.GenerateToken([new Claim(ClaimTypes.NameIdentifier, "u_1")]);

        var refreshed = service.RefreshToken(new RefreshTokenRequest { RefreshToken = response.RefreshToken });

        Assert.NotEqual(response.AccessToken, refreshed.AccessToken);
        Assert.NotEqual(response.RefreshToken, refreshed.RefreshToken);

        var handler = new JwtSecurityTokenHandler();
        var accessToken = handler.ReadJwtToken(refreshed.AccessToken);

        Assert.Equal(SecurityTokenTypes.Access, accessToken.Claims.First(c => c.Type == SecurityTokenTypes.TokenTypeClaim).Value);
        Assert.True(accessToken.ValidTo > DateTime.UtcNow);
    }

    [Fact]
    public void RefreshedAccessToken_ShouldNotContainRefreshRole()
    {
        var service = CreateService();
        var response = service.GenerateToken();

        var refreshed = service.RefreshToken(new RefreshTokenRequest { RefreshToken = response.RefreshToken });

        var accessToken = new JwtSecurityTokenHandler().ReadJwtToken(refreshed.AccessToken);

        Assert.DoesNotContain(accessToken.Claims, c =>
            c.Type == ClaimTypes.Role && c.Value == "api_refresh_token");
    }

    [Fact]
    public void RefreshedAccessToken_ShouldNotDuplicateAudienceClaim()
    {
        var service = CreateService();
        var response = service.GenerateToken();

        var refreshed = service.RefreshToken(new RefreshTokenRequest { RefreshToken = response.RefreshToken });

        var accessToken = new JwtSecurityTokenHandler().ReadJwtToken(refreshed.AccessToken);

        Assert.Single(accessToken.Claims, c => c.Type == JwtRegisteredClaimNames.Aud);
        Assert.Single(accessToken.Claims, c => c.Type == JwtRegisteredClaimNames.Exp);
    }

    [Fact]
    public void TryRefreshToken_ShouldReturnFalseOnFailure()
    {
        var service = CreateService();
        var response = service.GenerateToken();

        Assert.False(service.TryRefreshToken(new RefreshTokenRequest { RefreshToken = response.AccessToken }, out var result));
        Assert.Null(result);

        Assert.True(service.TryRefreshToken(new RefreshTokenRequest { RefreshToken = response.RefreshToken }, out var ok));
        Assert.NotNull(ok);
    }
    [Fact]
    public void RefreshToken_ShouldPreserveUserIdentity()
    {
        var service = new SecurityJwtTokenService(CreateOptions());
        var login = service.GenerateToken([
            new Claim(ClaimTypes.NameIdentifier, "u_1"),
            new Claim(ClaimTypes.Role, "admin")
        ]);

        var refreshed = service.RefreshToken(new RefreshTokenRequest { RefreshToken = login.RefreshToken });

        var claims = new JwtSecurityTokenHandler().ReadJwtToken(refreshed.AccessToken).Claims;

        Assert.Contains(claims, c => c.Type == ClaimTypes.NameIdentifier && c.Value == "u_1");
        Assert.Contains(claims, c => c.Type == ClaimTypes.Role && c.Value == "admin");
    }

    [Fact]
    public void RefreshToken_WithAccessToken_ShouldUseItsIdentity()
    {
        var service = new SecurityJwtTokenService(CreateOptions());
        var login = service.GenerateToken([
            new Claim(ClaimTypes.NameIdentifier, "u_1"),
            new Claim(ClaimTypes.Role, "admin")
        ]);

        var refreshed = service.RefreshToken(new RefreshTokenRequest
        {
            RefreshToken = login.RefreshToken,
            AccessToken = login.AccessToken
        });

        var claims = new JwtSecurityTokenHandler().ReadJwtToken(refreshed.AccessToken).Claims;

        Assert.Contains(claims, c => c.Type == ClaimTypes.NameIdentifier && c.Value == "u_1");
        Assert.Contains(claims, c => c.Type == ClaimTypes.Role && c.Value == "admin");
    }

    [Fact]
    public void RefreshToken_WithAccessTokenFromOtherSession_ShouldThrowSessionMismatch()
    {
        var service = new SecurityJwtTokenService(CreateOptions());
        var sessionA = service.GenerateToken([new Claim(ClaimTypes.NameIdentifier, "u_a")]);
        var sessionB = service.GenerateToken([new Claim(ClaimTypes.NameIdentifier, "u_b")]);

        var exception = Assert.Throws<SecurityTokenRefreshException>(() =>
            service.RefreshToken(new RefreshTokenRequest
            {
                RefreshToken = sessionA.RefreshToken,
                AccessToken = sessionB.AccessToken
            }));

        Assert.Equal(SecurityTokenRefreshFailure.SessionMismatch, exception.Failure);
    }

    [Fact]
    public void RefreshToken_WithTamperedAccessToken_ShouldThrowInvalidSignature()
    {
        var service = new SecurityJwtTokenService(CreateOptions());
        var login = service.GenerateToken([new Claim(ClaimTypes.NameIdentifier, "u_1")]);

        var tampered = login.AccessToken[..^2] + (login.AccessToken.EndsWith("AA", StringComparison.Ordinal) ? "BB" : "AA");

        var exception = Assert.Throws<SecurityTokenRefreshException>(() =>
            service.RefreshToken(new RefreshTokenRequest
            {
                RefreshToken = login.RefreshToken,
                AccessToken = tampered
            }));

        Assert.Equal(SecurityTokenRefreshFailure.InvalidSignature, exception.Failure);
    }

    [Fact]
    public void RefreshToken_WithRefreshTokenAsAccessToken_ShouldThrowWrongTokenType()
    {
        var service = new SecurityJwtTokenService(CreateOptions());
        var login = service.GenerateToken([new Claim(ClaimTypes.NameIdentifier, "u_1")]);

        var exception = Assert.Throws<SecurityTokenRefreshException>(() =>
            service.RefreshToken(new RefreshTokenRequest
            {
                RefreshToken = login.RefreshToken,
                AccessToken = login.RefreshToken
            }));

        Assert.Equal(SecurityTokenRefreshFailure.WrongTokenType, exception.Failure);
    }

    [Fact]
    public void RefreshToken_WhenValidatorRejects_ShouldThrowRevoked()
    {
        var service = new SecurityJwtTokenService(
            CreateOptions(),
            tokenValidator: new RejectAllTokenValidator());

        var login = service.GenerateToken([new Claim(ClaimTypes.NameIdentifier, "u_1")]);

        var exception = Assert.Throws<SecurityTokenRefreshException>(() =>
            service.RefreshToken(new RefreshTokenRequest { RefreshToken = login.RefreshToken }));

        Assert.Equal(SecurityTokenRefreshFailure.Revoked, exception.Failure);
    }

    [Fact]
    public void RefreshToken_WhenProviderReturnsNull_ShouldThrowRevoked()
    {
        var service = new SecurityJwtTokenService(
            CreateOptions(),
            refreshClaimsProvider: new NullClaimsProvider());

        var login = service.GenerateToken([new Claim(ClaimTypes.NameIdentifier, "u_1")]);

        var exception = Assert.Throws<SecurityTokenRefreshException>(() =>
            service.RefreshToken(new RefreshTokenRequest { RefreshToken = login.RefreshToken }));

        Assert.Equal(SecurityTokenRefreshFailure.Revoked, exception.Failure);
    }

    [Fact]
    public void RefreshToken_WhenProviderSuppliesClaims_ShouldUseThem()
    {
        var service = new SecurityJwtTokenService(
            CreateOptions(),
            refreshClaimsProvider: new FixedClaimsProvider([new Claim(ClaimTypes.Role, "editor")]));

        var login = service.GenerateToken([new Claim(ClaimTypes.Role, "admin")]);

        var refreshed = service.RefreshToken(new RefreshTokenRequest { RefreshToken = login.RefreshToken });

        var claims = new JwtSecurityTokenHandler().ReadJwtToken(refreshed.AccessToken).Claims;

        Assert.Contains(claims, c => c.Type == ClaimTypes.Role && c.Value == "editor");
        Assert.DoesNotContain(claims, c => c.Type == ClaimTypes.Role && c.Value == "admin");
    }

    [Fact]
    public void GeneratedTokens_ShouldShareSessionId()
    {
        var service = new SecurityJwtTokenService(CreateOptions());
        var login = service.GenerateToken([new Claim(ClaimTypes.NameIdentifier, "u_1")]);

        var handler = new JwtSecurityTokenHandler();
        var accessSid = handler.ReadJwtToken(login.AccessToken).Claims
            .First(c => c.Type == JwtRegisteredClaimNames.Sid).Value;
        var refreshSid = handler.ReadJwtToken(login.RefreshToken).Claims
            .First(c => c.Type == JwtRegisteredClaimNames.Sid).Value;

        Assert.Equal(accessSid, refreshSid);

        var refreshed = service.RefreshToken(new RefreshTokenRequest { RefreshToken = login.RefreshToken });
        var refreshedSid = handler.ReadJwtToken(refreshed.AccessToken).Claims
            .First(c => c.Type == JwtRegisteredClaimNames.Sid).Value;

        Assert.Equal(accessSid, refreshedSid);
    }

    private sealed class RejectAllTokenValidator : ISecurityTokenValidator
    {
        public bool IsTokenValid(ClaimsPrincipal principal) => false;
    }

    private sealed class NullClaimsProvider : IRefreshTokenClaimsProvider
    {
        public IEnumerable<Claim>? GetClaims(ClaimsPrincipal refreshPrincipal) => null;
    }

    private sealed class FixedClaimsProvider(IEnumerable<Claim> claims) : IRefreshTokenClaimsProvider
    {
        public IEnumerable<Claim>? GetClaims(ClaimsPrincipal refreshPrincipal) => claims;
    }
}
