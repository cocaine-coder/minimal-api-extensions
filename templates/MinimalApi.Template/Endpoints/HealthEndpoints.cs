using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using MinimalApi.Extensions.HttpResults;
using MinimalApi.Template.Configuration;

namespace MinimalApi.Template.Endpoints;

public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder builder)
    {
        var g = builder.MapGroup("health");
        g.MapGet("", Health);
        g.MapGet("bad", Bad);
        g.MapGet("cfg", Cfg);
        g.MapGet("crs", CustomResults);
        g.MapGet("boom", Boom);
        return builder;
    }

    private static Ok<string> Health()
    {
        return TypedResults.Ok("health");
    }

    private static Results<Ok<string>, BadRequest<string>> Bad(bool isBad = true)
    {
        return isBad ?
        TypedResults.BadRequest("bad") :
        TypedResults.Ok("ok");
    }

    private static Results<Custom200OkResult<string>, Custom200BadWithCodeResult> CustomResults(bool isBad = true)
    {
        return isBad ?
        TypedResults.Extensions.Bad(400, "bad") :
        TypedResults.Extensions.Ok("ok");
    }

    private static Ok<string> Cfg(IOptions<StorageConfiguration> options)
    {
        return TypedResults.Ok($"AppKey : {options.Value.AppKey}, AppSecret : {options.Value.AppSecret}");
    }

    private static void Boom()
    {
        throw new InvalidOperationException("demo");
    }
}