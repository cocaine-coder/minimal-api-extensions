using Microsoft.EntityFrameworkCore;
using MinimalApi.Extensions; // SourceGeneration 生成的 AutoConfigureOptions / AutoRegisterServices
using MinimalApi.Extensions.EFCore;
using MinimalApi.Extensions.EFCore.Npgsql;
using MinimalApi.Extensions.Scalar;
using MinimalApi.Extensions.Security;
using MinimalApi.Template.Data;
using MinimalApi.Template.Endpoints;
using MinimalApi.Template.Infrastructure;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration;

// Serilog：控制台 + 按天滚动、按级别分文件，全部在 appsettings 的 Serilog 节调整
builder.Host.UseSerilog(
    (context, config) => config.ReadFrom.Configuration(context.Configuration)
);

// JSON 序列化层 AOT 就绪：源生成上下文优先，未登记类型回退反射（保留解析链）
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonSerializerContext.Default);
})

// 源生成注册 [AutoDependencyInjection] 服务、绑定 [AutoConfigOption] 配置
.AutoConfigureOptions(configuration).AutoRegisterServices()

.AddOpenTelemetryFromConfiguration(configuration)

// JWT 认证，读取 appsettings 的 Jwt 配置节（SecretKey 至少 32 字节）
.AddJwtBearer(configuration.GetSection("Jwt"))

// 池化 DbContext + Npgsql（snake_case 命名约定 + 动态 JSON）
.AddPooledDbContext<AppDbContext, AppDbContextScopedFactory>(options =>
{
    options.UseNpgsql(
        configuration.GetConnectionString("Default"),
        npgsqlOptions => npgsqlOptions.ConfigureJson()
    );
})

.AddHybridCacheFromConfiguration(configuration)

// Scalar API 文档页（含 JWT 认证按钮）
.AddScalar(
    o =>
    {
        o.UseJwtBearer = true;
    }
)

.AddDefaultPolicyFromConfiguration(configuration)

// Channel 后台任务：端点入队，PingWorker 消费
.AddSingleton<PingQueue>()
.AddHostedService<PingWorker>()

// 未处理异常统一返回 HttpResults 失败格式，不泄露堆栈
// AddProblemDetails 是 ExceptionHandler 中间件的构造要求，实际输出由 GlobalExceptionHandler 接管
.AddExceptionHandler<GlobalExceptionHandler>()
.AddProblemDetails()

// DataAnnotations 参数校验（Microsoft.Extensions.Validation，端点签名类型自动源生成校验元数据）
.AddValidation()

// 验证失败/ProblemDetails 统一改写为 HttpResults 信封（覆盖默认实现，需注册在 AddProblemDetails 之后）
.AddSingleton<IProblemDetailsService, HttpResultsProblemDetailsService>()

// 官方健康检查：database 检查带 "ready" 标签，仅就绪探针执行
.AddHealthChecks().AddDbContextCheck<AppDbContext>("database", tags: ["ready"]);

var app = builder.Build();

app.UseSerilogRequestLogging();
app.UseExceptionHandler();
app.UseCors();

app.MapEndpoints();
app.MapScalar();

app.Run();
