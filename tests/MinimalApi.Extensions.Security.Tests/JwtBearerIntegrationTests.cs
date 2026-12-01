using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace MinimalApi.Extensions.Security.Tests;

public class JwtBearerIntegrationTests
{
    private const string SecretKey = "forbidden_watch_123123asdfasfsafsadfsfsa";

    private static async Task<(HttpClient Client, SecurityJwtTokenService TokenService)> CreateAppAsync(
        bool enableAccessTokenInUrlQuery = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();

        builder.Services.AddJwtBearer(new SecurityJwtBearerOptions
        {
            SecretKey = SecretKey,
            Issuer = "test-issuer",
            Audience = "test-audience",
            ClockSkewSeconds = 0,
            EnableAccessTokenInUrlQuery = enableAccessTokenInUrlQuery
        });

        var app = builder.Build();
        app.MapGet("/protected", () => Results.Ok("ok")).RequireAuthorization();
        await app.StartAsync(TestContext.Current.CancellationToken);

        var tokenService = app.Services.GetRequiredService<SecurityJwtTokenService>();
        return (app.GetTestClient(), tokenService);
    }

    [Fact]
    public async Task AccessToken_CanCallProtectedEndpoint()
    {
        var (client, tokenService) = await CreateAppAsync();
        var token = tokenService.GenerateToken([new Claim(ClaimTypes.NameIdentifier, "u_1")]);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);

        var response = await client.GetAsync("/protected", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task RefreshToken_CannotCallProtectedEndpoint()
    {
        var (client, tokenService) = await CreateAppAsync();
        var token = tokenService.GenerateToken();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.RefreshToken);

        var response = await client.GetAsync("/protected", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task TamperedToken_IsRejected()
    {
        var (client, tokenService) = await CreateAppAsync();
        var token = tokenService.GenerateToken();

        var tampered = token.AccessToken[..^2] + (token.AccessToken.EndsWith("AA", StringComparison.Ordinal) ? "BB" : "AA");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tampered);

        var response = await client.GetAsync("/protected", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ExpiredAccessToken_IsRejected()
    {
        var (client, _) = await CreateAppAsync();

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SecretKey));
        var expired = new JwtSecurityToken(
            "test-issuer",
            "test-audience",
            [
                new Claim(SecurityTokenTypes.TokenTypeClaim, SecurityTokenTypes.Access),
                new Claim(ClaimTypes.NameIdentifier, "u_1")
            ],
            DateTime.UtcNow.AddHours(-2),
            DateTime.UtcNow.AddHours(-1),
            new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(expired));

        var response = await client.GetAsync("/protected", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task QueryToken_IsIgnoredWhenDisabled()
    {
        var (client, tokenService) = await CreateAppAsync();
        var token = tokenService.GenerateToken();

        var response = await client.GetAsync($"/protected?access_token={token.AccessToken}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task QueryToken_IsAcceptedWhenEnabled()
    {
        var (client, tokenService) = await CreateAppAsync(enableAccessTokenInUrlQuery: true);
        var token = tokenService.GenerateToken();

        var response = await client.GetAsync($"/protected?access_token={token.AccessToken}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task QueryToken_DoesNotOverrideAuthorizationHeader()
    {
        var (client, tokenService) = await CreateAppAsync(enableAccessTokenInUrlQuery: true);
        var token = tokenService.GenerateToken();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);

        var response = await client.GetAsync("/protected?access_token=invalid.token.value", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
