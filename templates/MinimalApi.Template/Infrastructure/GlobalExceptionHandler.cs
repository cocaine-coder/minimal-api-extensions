using Microsoft.AspNetCore.Diagnostics;

namespace MinimalApi.Template.Infrastructure;

// 未处理异常统一转成 HttpResults 失败格式（HTTP 200，与库风格一致，不泄露堆栈）
public class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken
    )
    {
        logger.LogError(exception, "Unhandled exception on {Path}", httpContext.Request.Path);

        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = "application/json";
        await httpContext.Response.WriteAsync(
            """{"success":false,"error":"internal server error"}""",
            cancellationToken
        );
        return true;
    }
}
