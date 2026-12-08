namespace MinimalApi.Template.Endpoints;


public static class Extensions
{
    public static IEndpointRouteBuilder MapEndpoints(this IEndpointRouteBuilder builder)
    {

        // 探针用绝对路径注册在根上，不进 api/v1 分组（分组内会再拼接前缀）
        builder.MapProbeEndpoints();

        builder.MapGroup("api/v1")
               .MapHealthEndpoints()
               .MapAuthEndpoints()
               .MapCacheEndpoints()
               .MapNotesEndpoints()
               .MapJobsEndpoints();

        return builder;
    }
}