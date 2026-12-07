namespace MinimalApi.Template.Endpoints;


public static class Extensions
{
    public static IEndpointRouteBuilder MapEndpoints(this IEndpointRouteBuilder builder)
    {

        builder.MapGroup("api/v1")
               .MapHealthEndpoints()
               .MapAuthEndpoints();

        return builder;
    }
}