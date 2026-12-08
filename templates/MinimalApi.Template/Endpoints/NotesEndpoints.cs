using System.ComponentModel.DataAnnotations;
using MinimalApi.Extensions.HttpResults;

namespace MinimalApi.Template.Endpoints;

// DataAnnotations 校验示例模型：AddValidation() 的源生成器会自动为端点签名中的类型生成校验元数据
public record NoteRequest(
    [property: Required, MinLength(2), MaxLength(64)] string Title,
    [property: Range(1, 1000)] int Priority
);

public static class NotesEndpoints
{
    public static IEndpointRouteBuilder MapNotesEndpoints(this IEndpointRouteBuilder builder)
    {
        var g = builder.MapGroup("notes");
        g.MapPost("", Create);
        return builder;
    }

    // 校验失败时由 HttpResultsProblemDetailsService 统一返回
    // {"success":false,"error":"Title: The Title field is required.; ..."}（HTTP 200）
    private static Custom200OkResult<NoteRequest> Create(NoteRequest note)
    {
        return TypedResults.Extensions.Ok(note);
    }
}
