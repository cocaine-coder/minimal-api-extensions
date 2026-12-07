using Microsoft.EntityFrameworkCore;
using MinimalApi.Extensions; // SourceGeneration 生成的 AutoConfigureOptions / AutoRegisterServices
using MinimalApi.Extensions.EFCore;
using MinimalApi.Extensions.EFCore.Npgsql;
using MinimalApi.Extensions.HttpResults;
using MinimalApi.Extensions.Scalar;
using MinimalApi.Extensions.Security;
using MinimalApi.Template.Data;
using MinimalApi.Template.Endpoints;
using MinimalApi.Template.Infrastructure;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Serilog：控制台 + 按天滚动、按级别分文件，全部在 appsettings 的 Serilog 节调整
builder.Host.UseSerilog(
    (context, config) => config.ReadFrom.Configuration(context.Configuration)
);

// JWT 认证，读取 appsettings 的 Jwt 配置节（SecretKey 至少 32 字节）
builder.Services.AddJwtBearer(builder.Configuration.GetSection("Jwt"));

// 池化 DbContext + Npgsql（snake_case 命名约定 + 动态 JSON）
builder.Services.AddPooledDbContext<AppDbContext, AppDbContextScopedFactory>(options =>
{
    options.UseNpgsql(
        builder.Configuration.GetConnectionString("Default"),
        npgsqlOptions => npgsqlOptions.ConfigureJson()
    );
});

// Scalar API 文档页（含 JWT 认证按钮）
builder.Services.AddScalar(
    o =>
    {
        o.UseJwtBearer = true;
    }
);

// CORS 默认策略：appsettings 的 Cors:AllowedOrigins，"*" 为全允许，否则按列表允许并支持凭据
var corsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(
    options =>
        options.AddDefaultPolicy(
            policy =>
            {
                if (corsOrigins.Contains("*"))
                {
                    policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
                }
                else
                {
                    policy
                        .WithOrigins(corsOrigins)
                        .AllowAnyHeader()
                        .AllowAnyMethod()
                        .AllowCredentials();
                }
            }
        )
);

// 未处理异常统一返回 HttpResults 失败格式，不泄露堆栈
// AddProblemDetails 是 ExceptionHandler 中间件的构造要求，实际输出由 GlobalExceptionHandler 接管
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

// 源生成注册 [AutoDependencyInjection] 服务、绑定 [AutoConfigOption] 配置
builder.Services.AutoConfigureOptions(builder.Configuration).AutoRegisterServices();

var app = builder.Build();

app.UseSerilogRequestLogging();
app.UseExceptionHandler();
app.UseCors();

app.MapEndpoints();

app.MapScalar();

app.Run();
