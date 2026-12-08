# AI 编码规范 — MinimalApi.Template

本仓库是基于 MinimalApi.Extensions.\* 系列扩展的 ASP.NET Core Minimal API 脚手架（.NET 10，Minimal API 风格）。
新增功能、修改代码时必须遵循以下约定；与约定冲突的"更常见写法"一律让位于本文档。

## 目录与分层

- `Endpoints/`：每个业务域一个静态类 `XxxEndpoints`，只暴露 `MapXxxEndpoints(this IEndpointRouteBuilder)` 扩展方法；
  处理器写成 `private static` 方法，端点用**方法组**引用（`g.MapGet("x", Handler)`），不写内联大 lambda。
  所有分组在 `Endpoints/Extensions.cs` 的 `MapEndpoints` 中统一接线；业务端点进 `api/v1` 分组，健康探针用绝对路径、不进分组。
- `Services/Abstractions/`：**先在这里定义接口** `IXxx`；`Services/` 放实现类。跨层引用只依赖接口。
- `Configuration/`：强类型配置类，标注 `[AutoConfigOption("节名")]`。
- `Data/`：`AppDbContext` 与池化工厂 `AppDbContextScopedFactory`（按请求重置的状态在 `OnCreateDbContext` 覆盖）。
- `Infrastructure/`：横切设施——异常处理、ProblemDetails 改写、序列化上下文、后台任务队列/Worker、
  配置驱动的 `AddXxxFromConfiguration` 注册扩展（见 `HybridCache.cs`、`Cors.cs`、`OpenTelemetry.cs`）。

## 注册与注入

- 服务注册一律走源生成：实现类标注
  `[AutoDependencyInjection(ServiceLifetime.X, InterfaceTypes = [typeof(IXxx)])]`，
  由 `AutoRegisterServices()` 完成注册；**禁止手写 `AddScoped`/`AddSingleton`/`AddTransient`**
  （例外仅限无接口的框架约定类型，如 `PingQueue` 这类队列载体与 `BackgroundService`）。
- 配置绑定一律走 `[AutoConfigOption]` + `AutoConfigureOptions(configuration)`；**禁止手写 `services.Configure<T>`**。
- Program.cs 保持"单链式注册 + 每段一行中文注释"的形态；新增基础设施先抽成
  `Infrastructure/XxxExtensions.AddXxxFromConfiguration(this IServiceCollection, IConfiguration)`，再接进链，不把配置读取逻辑堆进 Program.cs。

## API 约定

- 返回值一律 `TypedResults.Extensions.Ok/Bad`（HTTP 恒 200，信封 `{"success":...}`）。
  `Bad` 的 error 参数按库约定传**自带引号的 JSON 字符串**，如 `Bad("\"invalid id\"")`。
- 出入参用 `record` + DataAnnotations（`[property: Required]` 等），`AddValidation()` 自动校验；
  **禁止手写 if 校验**。校验失败已由 `HttpResultsProblemDetailsService` 统一转成信封，无需自行捕获。
- 新增端点的出入参类型**必须**在 `Infrastructure/AppJsonSerializerContext.cs` 登记 `[JsonSerializable]`，
  否则该类型走反射回退（不报错，但 AOT 不友好）。
- 受保护端点加 `.RequireAuthorization()`；令牌签发/刷新只用 `SecurityJwtTokenService`，不自行拼 JWT。

## 序列化

- HTTP、HybridCache L2、ProblemDetails 共用同一份 `IOptions<JsonOptions>`（`Microsoft.AspNetCore.Http.Json`）。
- 手写 JSON 时用 `options.GetTypeInfo<T>()` 元数据 API（配合 RequestServices 解析，参考
  `Custom200OkResult`、`HttpResultsProblemDetailsService` 的写法）；不用无参 `JsonSerializer.Serialize`，
  更不用字符串拼接内插未转义的值。

## 日志

- 注入 `ILogger<T>`；Serilog 的级别、sink（控制台/按天 app/error 分文件）只通过 appsettings `Serilog` 节调整，
  不在代码里配置 sink。禁止把敏感信息（密钥、完整令牌）写入日志。

## 后台任务

- 模式：`Channel` 队列（`Infrastructure/PingQueue`）+ `BackgroundService` 消费（`PingWorker`）；
  端点入队即返回，不在请求线程做重活。

## 配置

- 一切可调项进 appsettings（`Cache:Provider`、`Cors:AllowedOrigins`、`OpenTelemetry:OtlpEndpoint`、
  `Jwt`、`ConnectionStrings` 等），代码里不写死环境相关值。

## 风格与验证

- 使用 C# 12+ 现代语法：主构造函数、集合表达式、`required`；与现有文件保持一致，不顺手重构无关代码。
- 改完必须 `dotnet build` 零警告通过；端点行为参考 `MinimalApi.Template.http` 补充测试请求。
- 扩展包升级需同步 `MinimalApi.Template.csproj` 的 `PackageReference` 版本（当前 1.0.3）。
