using System.Text.Json;
using Microsoft.Extensions.Options;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace MinimalApi.Template.Infrastructure;

// 框架的验证失败/ProblemDetails 响应默认是 400 + RFC7807 格式，
// 这里统一改写成 HttpResults 失败信封并把状态码归一到 200，与 TypedResults.Extensions.Bad 风格一致。
// 序列化方式与 MinimalApi.Extensions.HttpResults 保持一致：从 RequestServices 取 IOptions<JsonOptions>，
// 用 GetTypeInfo 元数据 API（AOT 安全）
public class HttpResultsProblemDetailsService : IProblemDetailsService
{
    public async ValueTask WriteAsync(ProblemDetailsContext context)
    {
        var httpContext = context.HttpContext;
        var message = ResolveMessage(context);

        var jsonSerializerOptions =
            httpContext.RequestServices.GetService<IOptions<JsonOptions>>()!.Value.SerializerOptions;

        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = "application/json";
        await httpContext.Response.WriteAsync(
            "{\"success\":false,\"error\":"
                + JsonSerializer.Serialize(
                    message,
                    jsonSerializerOptions.GetTypeInfo<string>()
                )
                + "}"
        );
    }

    private static string ResolveMessage(ProblemDetailsContext context)
    {
        // minimal API 验证失败的实际类型是 HttpValidationProblemDetails，
        // 注意它直接派生自 ProblemDetails（不是 MVC 的 ValidationProblemDetails），字段错误在其 Errors 属性
        if (context.ProblemDetails is HttpValidationProblemDetails { Errors.Count: > 0 } validation)
        {
            return string.Join(
                "; ",
                validation.Errors.Select(kv => $"{kv.Key}: {string.Join(", ", kv.Value)}")
            );
        }

        return context.ProblemDetails.Detail ?? context.ProblemDetails.Title ?? "error";
    }
}
