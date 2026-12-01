using Xunit;

namespace MinimalApi.Extensions.Security.Tests;

public class SecurityJwtBearerOptionsTests
{
    private const string ValidSecretKey = "forbidden_watch_123123asdfasfsafsadfsfsa";

    [Fact]
    public void Validate_ShouldThrowWhenSecretKeyTooShort()
    {
        var options = new SecurityJwtBearerOptions { SecretKey = "short" };

        var exception = Assert.Throws<InvalidOperationException>(() => options.Validate());
        Assert.Contains("SecretKey", exception.Message);
    }

    [Fact]
    public void Validate_ShouldThrowWhenSecretKeyMissing()
    {
        var options = new SecurityJwtBearerOptions { SecretKey = null! };

        Assert.Throws<InvalidOperationException>(() => options.Validate());
    }

    [Fact]
    public void Validate_ShouldThrowWhenExpiryInvalid()
    {
        var options = new SecurityJwtBearerOptions { SecretKey = ValidSecretKey, AccessTokenExpirySeconds = 0 };

        Assert.Throws<InvalidOperationException>(() => options.Validate());
    }

    [Fact]
    public void Validate_ShouldThrowWhenRequiredIssuerMissing()
    {
        var options = new SecurityJwtBearerOptions { SecretKey = ValidSecretKey, RequireIssuer = true };

        Assert.Throws<InvalidOperationException>(() => options.Validate());
    }

    [Fact]
    public void Validate_ShouldThrowWhenRequiredAudienceMissing()
    {
        var options = new SecurityJwtBearerOptions { SecretKey = ValidSecretKey, RequireAudience = true };

        Assert.Throws<InvalidOperationException>(() => options.Validate());
    }

    [Fact]
    public void Validate_ShouldPassWithValidOptions()
    {
        var options = new SecurityJwtBearerOptions
        {
            SecretKey = ValidSecretKey,
            Issuer = "issuer",
            Audience = "audience",
            RequireIssuer = true,
            RequireAudience = true
        };

        options.Validate();
    }

    [Fact]
    public void ClockSkew_ShouldDefaultTo30Seconds()
    {
        var options = new SecurityJwtBearerOptions { SecretKey = ValidSecretKey };

        Assert.Equal(TimeSpan.FromSeconds(30), options.CreateAccessTokenValidationParameters().ClockSkew);
    }

    [Fact]
    public void RefreshTokenValidation_ShouldValidateLifetimeByDefault()
    {
        var options = new SecurityJwtBearerOptions { SecretKey = ValidSecretKey };

        Assert.True(options.CreateRefreshTokenValidationParameters().ValidateLifetime);
        Assert.False(options.CreateRefreshTokenValidationParameters(validateLifetime: false).ValidateLifetime);
    }

    [Fact]
    public void AccessTokenValidation_ShouldAlwaysValidateLifetime()
    {
        var options = new SecurityJwtBearerOptions { SecretKey = ValidSecretKey };

        Assert.True(options.CreateAccessTokenValidationParameters().ValidateLifetime);
    }
}
