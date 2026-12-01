using System.Security.Claims;
using Xunit;

namespace MinimalApi.Extensions.Security.Tests;

public class SecurityTokenTypeValidatorTests
{
    [Fact]
    public void IsAccessToken_ShouldReturnTrueForAccessTokenType()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(SecurityTokenTypes.TokenTypeClaim, SecurityTokenTypes.Access)]));

        Assert.True(SecurityTokenTypeValidator.IsAccessToken(principal));
        Assert.False(SecurityTokenTypeValidator.IsRefreshToken(principal));
    }

    [Fact]
    public void IsAccessToken_ShouldReturnFalseForRefreshTokenType()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(SecurityTokenTypes.TokenTypeClaim, SecurityTokenTypes.Refresh)]));

        Assert.False(SecurityTokenTypeValidator.IsAccessToken(principal));
        Assert.True(SecurityTokenTypeValidator.IsRefreshToken(principal));
    }

    [Fact]
    public void IsAccessToken_ShouldReturnFalseWhenClaimMissing()
    {
        Assert.False(SecurityTokenTypeValidator.IsAccessToken(null));
        Assert.False(SecurityTokenTypeValidator.IsAccessToken(new ClaimsPrincipal(new ClaimsIdentity())));
    }
}
