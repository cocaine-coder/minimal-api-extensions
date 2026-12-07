using System.Security.Claims;
using MinimalApi.Extensions.HttpResults;
using MinimalApi.Extensions.Security;
using MinimalApi.Extensions.Security.Models;

namespace MinimalApi.Template.Endpoints;

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder builder)
    {
        var g = builder.MapGroup("auth");
        g.MapPost("login", Login);
        g.MapPost("refresh", Refresh);
        g.MapGet("profile", Profile).RequireAuthorization();
        return builder;
    }

    // 签发 AccessToken / RefreshToken，示例带 Name 声明，登录后 /profile 可见
    private static Custom200OkResult<JwtTokenResponse> Login(SecurityJwtTokenService jwtTokenService)
    {
        return TypedResults.Extensions.Ok(
            jwtTokenService.GenerateToken([new Claim(ClaimTypes.Name, "demo-user")])
        );
    }

    // 用 RefreshToken 换新令牌（注意：RefreshTokenRequest 需带 accessToken 时按库要求传入）
    private static IResult Refresh(
        SecurityJwtTokenService jwtTokenService,
        RefreshTokenRequest request
    )
    {
        return jwtTokenService.TryRefreshToken(request, out var response)
            ? TypedResults.Extensions.Ok(response)
            : TypedResults.Extensions.Bad("\"refresh token invalid\"");
    }

    private static Custom200OkResult<string> Profile(ClaimsPrincipal user)
    {
        return TypedResults.Extensions.Ok(user.Identity?.Name);
    }
}
