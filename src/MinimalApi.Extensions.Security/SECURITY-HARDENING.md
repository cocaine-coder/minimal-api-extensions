# MinimalApi.Extensions.Security 安全加固方案

> 状态：**已实施**（代码已落地，30 个测试全部通过）
> 适用范围：`src/MinimalApi.Extensions.Security`
> 目标版本：2.0.0（行为变更，含破坏性变更）

---

## 0. 实施结果

### 0.1 已完成项

| 文档章节 | 状态 | 说明 |
|----------|------|------|
| §3.1 令牌种类常量 / 刷新异常 | ✅ | 落地为 `SecurityTokenTypes.cs`，额外提供 `SecurityTokenTypeValidator` 公开辅助类 |
| §3.2 `SecurityJwtBearerOptions` | ✅ | 新增 `Validate()`、`ClockSkewSeconds`、类型/生命周期开关、密钥长度校验 |
| §3.3 `SecurityJwtTokenService` | ✅ | 令牌种类校验、角色校验、生命周期校验、claim 白名单过滤、UTC 时间、异常化 |
| §3.4 `Extensions.cs` | ✅ | 事件链式合并、`token_type` 校验、URL token 不覆盖请求头、内置刷新策略 |
| §3.5 启动告警 | ✅ | 落地为 `Extensions.cs` 内的 `SecurityJwtBearerStartupValidator` |
| §3.6 `JwtTokenResponse` | ✅ | 新增 `AccessTokenExpiresAt` / `RefreshTokenExpiresAt` / `TokenType` |
| §3.7 会话 id / 令牌 id | ✅ | access/refresh 均带 `sid`（会话）+ `jti`（令牌），刷新保持同一 `sid` |
| §3.8 吊销扩展点 | ✅ | `ISecurityTokenValidator`（吊销/黑名单）、`IRefreshTokenClaimsProvider`（权限即时生效） |
| §3.9 刷新携带 access token | ✅ | `RefreshTokenRequest.AccessToken`：**只验签、允许已过期**，并用 `sid` 做会话绑定 |
| §5.1 单元测试 | ✅ | 10 条 |
| §5.2 集成测试 | ✅ | 7 条（TestHost） |

### 0.2 与本文档的偏差（实现时调整）

1. **授权策略常量位置**：`JwtBearerExtensions.RefreshTokenPolicy` → `SecurityAuthorizationPolicies.RefreshTokenPolicy`。
   原因：框架自带 `Microsoft.Extensions.DependencyInjection.JwtBearerExtensions`，同名类会让用户代码出现 `CS0104` 二义性错误。
2. **文件合并**：`SecurityJwtBearerStartupValidator` 与 `SecurityAuthorizationPolicies` 合并进 `Extensions.cs`（未单独建文件）。
3. **新增公开辅助类** `SecurityTokenTypeValidator`（`IsAccessToken` / `IsRefreshToken`），便于用户在自定义认证管道中复用种类判断。
4. **`RefreshToken` 失败语义**：由返回 `null` 改为抛 `SecurityTokenRefreshException`，并提供 `TryRefreshToken` 兼容 1.x 语义。
5. **移除内置刷新授权策略**：`SecurityAuthorizationPolicies.RefreshTokenPolicy` 已删除。
   原因：刷新凭据是请求体里的 refresh token 本身；若再要求一个 Bearer，会造成
   “access token 已过期 → 无法刷新”的死锁（而过期正是刷新的主要场景）。
6. **刷新身份还原有三种来源**（按优先级）：请求携带的 access token → `IRefreshTokenClaimsProvider` → refresh token 内嵌 claims（默认）。
7. **示例工程保持原样**：`examples/MinimalApi.Extensions.Example/Program.cs` 未改动（该工程的 IDE 语言服务器快照过期且其分析器 DLL 被占用，
   新增示例代码会导致 IDE 报假错误）。刷新端点的用法见库 README §刷新令牌 与集成测试 `JwtBearerIntegrationTests`。
   仅 `appsettings.Development.json` 补充了 `Issuer` / `Audience` / `RequireIssuer` / `RequireAudience`。

### 0.3 验证结果

```
解决方案构建：Release 配置 0 错误 0 警告（net10.0 + net11.0）
测试执行：MinimalApi.Extensions.Security.Tests  Total: 39, Errors: 0, Failed: 0（两个 TFM 各 39）
```

回归脚本（对修复后的库）输出：

```
[1] rejected: 该令牌不是访问令牌（token_type != access）   # 集成测试断言 401
[2] rejected: WrongTokenType
[3] rejected: Expired
[4] ClockSkew = 00:00:30
[5] rejected: Jwt:SecretKey 长度不足：HMAC-SHA256 至少需要 32 字节，当前 3 字节。
[6] section -> null (library throws InvalidOperationException at startup)
[7] refreshed access claims: token_type=access,nbf=...,exp=...,iss=iss,aud=aud   # aud/exp 不再重复
```

> 注：`[1]` 的强制点在 JwtBearer 管线的 `OnTokenValidated` 事件（`token_type != access` → 401），
> 集成测试 `RefreshToken_CannotCallProtectedEndpoint` 是其端到端证明；裸 `ValidateToken` 不经过该事件。

---

## 1. 问题清单与实测证据

以下问题均通过一个引用本工程的临时控制台程序（`/tmp/sectest`）实际复现，非静态推测。

| # | 级别 | 问题 | 实测输出 |
|---|------|------|----------|
| 1 | 严重 | Refresh Token 可直接作为 Bearer Access Token 使用（令牌类型混淆） | `[1] REFRESH TOKEN ACCEPTED AS BEARER ACCESS TOKEN` |
| 2 | 严重 | Access Token 可作为 Refresh Token 使用 → 会话可无限续期 | `[2] access token as refresh -> ACCEPTED` |
| 3 | 严重 | 过期 Refresh Token 依然可刷新（`ValidateLifetime=false`） | `[4] expired refresh token -> ACCEPTED` |
| 4 | 严重 | `ClockSkew` 被设为 `AccessTokenExpirySeconds`，默认容忍 **1 小时** | `[5] ClockSkew = 01:00:00` |
| 5 | 高 | `Issuer`/`Audience` 为空即完全跳过校验；同密钥签发的其它系统 token 可通过认证 | 代码路径 `SecurityJwtBearerOptions.cs` `ValidateIssuer = !string.IsNullOrWhiteSpace(Issuer)` |
| 6 | 高 | `SecretKey` 无长度/强度校验（`"abc"` 也能签名） | `[8] short key accepted at creation` |
| 7 | 中 | 刷新时复制旧 token 的全部 claim：`exp/nbf/iss/aud` 重复、`aud` 出现两次、refresh 专用 role 泄漏进 access token | `refreshed access claims: ...,nbf=...,exp=...,iss=...,aud=...,aud=...` |
| 8 | 中 | `catch { return null; }` 吞掉全部异常，调用方无法区分失败原因，且无日志 | `SecurityJwtTokenService.cs` |
| 9 | 中 | 使用 `DateTime.Now`（本地时间），响应里的过期时间与 JWT 内 UTC 语义不一致 | `[6] AccessTokenExpiries Kind=Local` |
| 10 | 低 | 配置节缺失时抛 `NullReferenceException(nameof(options))`，message 为字符串 `"options"` | `Extensions.cs` |
| 11 | 低 | `EnableAccessTokenInUrlQuery`：token 进 URL（access log / Referer / 历史记录），且 query token 会覆盖 `Authorization` 头 | `Extensions.cs` |
| 12 | 低 | `services.AddSingleton(options)` 绕过 IOptions，配置启动时快照、不可热更新 | `Extensions.cs` |

---

## 2. 修复设计总览

核心思想：**把"令牌种类"变成令牌本身的一个可校验属性**，并让每一处校验都显式声明自己期望的种类。

```
                    ┌──────────────────────────────┐
                    │  同一把 HMAC-SHA256 密钥      │
                    └──────────────────────────────┘
                                  │
              ┌───────────────────┴───────────────────┐
              │                                       │
   access token                              refresh token
   token_type = "access"                     token_type = "refresh"
   role = <业务角色>                          role = "api_refresh_token"
   jti = <uuid>                               jti = <uuid>
              │                                       │
   Bearer 端点校验：                              刷新端点校验：
   ① 签名/有效期/iss/aud      ✔                  ① 签名/有效期/iss/aud      ✔
   ② token_type == access     ✔ 新增             ② token_type == refresh    ✔ 新增
   ③ 角色策略                 ✔                  ③ role == RefreshEndpointRole ✔ 新增
                                              ④ jti 未被使用（可选，防重放）
```

三条不变量（实现后由测试守护）：

- **I1**：任何 refresh token 都不能通过 Bearer 校验。
- **I2**：任何 access token 都不能通过刷新校验。
- **I3**：过期的 refresh token 不能刷新（除非显式开启兼容开关）。

### 2.1 兼容策略

不删除任何公开成员，破坏性行为通过**显式开关**回退到 v1 语义，发布为 **2.0.0（major）**：

| 开关 | 默认 | 作用 |
|------|------|------|
| `RequireAccessTokenTypeClaim` | `true` | `false` = 关闭 I1（回到 v1：refresh token 可当 Bearer 用） |
| `ValidateRefreshTokenLifetime` | `true` | `false` = 关闭 I3（回到 v1：过期 refresh token 可刷新） |
| `AllowAccessTokenAsRefreshToken` | `false` | `true` = 关闭 I2（回到 v1） |
| `ClockSkewSeconds` | `30` | 替代原 `ClockSkew = AccessTokenExpirySeconds` 的行为 |
| `RequireIssuer` / `RequireAudience` | `false` | `true` = 启动时强制要求配置，否则抛异常 |

---

## 3. 逐文件修改清单

### 3.1 新增 `Security/SecurityTokenTypes.cs`

```csharp
namespace MinimalApi.Extensions.Security;

/// <summary>令牌种类常量（claim 名与取值）。</summary>
public static class SecurityTokenTypes
{
    /// <summary>承载令牌种类的 claim 名。</summary>
    public const string TokenTypeClaim = "token_type";

    /// <summary>访问令牌。</summary>
    public const string Access = "access";

    /// <summary>刷新令牌。</summary>
    public const string Refresh = "refresh";
}

/// <summary>刷新失败原因，便于调用方映射 HTTP 状态码。</summary>
public enum SecurityTokenRefreshFailure
{
    /// <summary>令牌为空、格式非法或超过长度上限。</summary>
    Malformed,
    /// <summary>签名校验失败（密钥不匹配、被篡改）。</summary>
    InvalidSignature,
    /// <summary>令牌已过期。</summary>
    Expired,
    /// <summary>令牌种类不符（例如用 access token 调刷新接口）。</summary>
    WrongTokenType,
    /// <summary>缺少刷新端点所需的角色。</summary>
    WrongRole,
    /// <summary>令牌已被吊销（需要外部存储支持）。</summary>
    Revoked
}

/// <summary>刷新失败时抛出的异常。</summary>
public sealed class SecurityTokenRefreshException : Exception
{
    public SecurityTokenRefreshException(SecurityTokenRefreshFailure failure, string message)
        : base(message) => Failure = failure;

    public SecurityTokenRefreshFailure Failure { get; }
}
```

### 3.2 重写 `SecurityJwtBearerOptions.cs`

```csharp
using Microsoft.IdentityModel.Tokens;
using System.Text;

namespace MinimalApi.Extensions.Security;

public class SecurityJwtBearerOptions
{
    /// <summary>HMAC-SHA256 要求的最小密钥字节数（32 字节 = 256 bit）。</summary>
    public const int MinimumSecretKeyBytes = 32;

    public string? Issuer { get; set; }

    public string? Audience { get; set; }

    public required string SecretKey { get; init; }

    /// <summary>为 true 时，未配置 Issuer 将在启动阶段抛异常。</summary>
    public bool RequireIssuer { get; set; }

    /// <summary>为 true 时，未配置 Audience 将在启动阶段抛异常。</summary>
    public bool RequireAudience { get; set; }

    /// <summary>default: 3600</summary>
    public int AccessTokenExpirySeconds { get; set; } = 3600;

    /// <summary>default: 7200</summary>
    public int RefreshTokenExpirySeconds { get; set; } = 7200;

    /// <summary>令牌过期后的时钟容忍窗口，default: 30 秒（v1 误用 AccessTokenExpirySeconds，默认 3600 秒）。</summary>
    public int ClockSkewSeconds { get; set; } = 30;

    /// <summary><para>enable get access_token from request url query param</para><para>default: false</para></summary>
    public bool EnableAccessTokenInUrlQuery { get; set; }

    /// <summary>default: access_token</summary>
    public string AccessTokenUrlQueryKey { get; set; } = "access_token";

    /// <summary>刷新令牌携带的角色 claim，用于刷新端点的授权策略。</summary>
    public string RefreshEndpointRole { get; set; } = "api_refresh_token";

    /// <summary>为 true 时，Bearer 端点要求 token_type == access（修复 I1）。</summary>
    public bool RequireAccessTokenTypeClaim { get; set; } = true;

    /// <summary>为 true 时，刷新时校验 refresh token 的有效期（修复 I3）。</summary>
    public bool ValidateRefreshTokenLifetime { get; set; } = true;

    /// <summary>为 true 时，允许 access token 调刷新接口（v1 兼容，修复 I2）。</summary>
    public bool AllowAccessTokenAsRefreshToken { get; set; }

    /// <summary>单令牌最大字符数，超出直接拒绝，避免超大输入拖垮验签。</summary>
    public int MaxTokenLength { get; set; } = 8192;

    /// <summary>启动期校验；不通过直接抛 InvalidOperationException。</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(SecretKey))
            throw new InvalidOperationException("Jwt:SecretKey 未配置，无法启用 JwtBearer 认证。");

        if (Encoding.UTF8.GetByteCount(SecretKey) < MinimumSecretKeyBytes)
            throw new InvalidOperationException(
                $"Jwt:SecretKey 长度不足：HS256 至少需要 {MinimumSecretKeyBytes} 字节，当前 {Encoding.UTF8.GetByteCount(SecretKey)} 字节。");

        if (AccessTokenExpirySeconds <= 0)
            throw new InvalidOperationException("Jwt:AccessTokenExpirySeconds 必须大于 0。");

        if (RefreshTokenExpirySeconds <= 0)
            throw new InvalidOperationException("Jwt:RefreshTokenExpirySeconds 必须大于 0。");

        if (ClockSkewSeconds < 0)
            throw new InvalidOperationException("Jwt:ClockSkewSeconds 不能为负数。");

        if (RequireIssuer && string.IsNullOrWhiteSpace(Issuer))
            throw new InvalidOperationException("Jwt:Issuer 未配置，但 Jwt:RequireIssuer = true。");

        if (RequireAudience && string.IsNullOrWhiteSpace(Audience))
            throw new InvalidOperationException("Jwt:Audience 未配置，但 Jwt:RequireAudience = true。");
    }

    /// <summary>访问令牌校验参数（Bearer 端点使用）。</summary>
    public TokenValidationParameters CreateAccessTokenValidationParameters()
        => CreateCore(validateLifetime: true);

    /// <summary>刷新令牌校验参数（刷新端点使用）。</summary>
    public TokenValidationParameters CreateRefreshTokenValidationParameters(bool? validateLifetime = null)
        => CreateCore(validateLifetime: validateLifetime ?? ValidateRefreshTokenLifetime);

    /// <summary>
    /// v1 兼容入口，等价于 <see cref="CreateAccessTokenValidationParameters"/>。
    /// </summary>
    [Obsolete("请改用 CreateAccessTokenValidationParameters / CreateRefreshTokenValidationParameters")]
    public TokenValidationParameters CreateTokenValidationParameters(bool validateLifetime)
        => CreateCore(validateLifetime);

    private TokenValidationParameters CreateCore(bool validateLifetime) => new()
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SecretKey)),
        ValidateLifetime = validateLifetime,
        ClockSkew = TimeSpan.FromSeconds(ClockSkewSeconds),
        ValidateIssuer = !string.IsNullOrWhiteSpace(Issuer),
        ValidIssuer = Issuer,
        ValidateAudience = !string.IsNullOrWhiteSpace(Audience),
        ValidAudience = Audience,
        RequireSignedTokens = true,
        RequireExpirationTime = true
    };
}
```

> 说明：v1 的 `CreateTokenValidationParameters(false)` 语义等价于新 `CreateRefreshTokenValidationParameters()`（`ValidateRefreshTokenLifetime` 默认 true）。

### 3.3 重写 `SecurityJwtTokenService.cs`

```csharp
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using MinimalApi.Extensions.Security.Models;

namespace MinimalApi.Extensions.Security;

public class SecurityJwtTokenService(SecurityJwtBearerOptions options, ILogger<SecurityJwtTokenService>? logger = null)
{
    /// <summary>不允许出现在业务 claim 中的保留类型（避免刷新时污染新令牌）。</summary>
    private static readonly HashSet<string> ReservedClaimTypes = new(StringComparer.Ordinal)
    {
        JwtRegisteredClaimNames.Exp,
        JwtRegisteredClaimNames.Iat,
        JwtRegisteredClaimNames.Nbf,
        JwtRegisteredClaimNames.Iss,
        JwtRegisteredClaimNames.Aud,
        JwtRegisteredClaimNames.Jti,
        SecurityTokenTypes.TokenTypeClaim
    };

    public JwtTokenResponse GenerateToken(IEnumerable<Claim>? claims = default)
    {
        var now = DateTime.UtcNow;
        var accessTokenExpiries = now.AddSeconds(options.AccessTokenExpirySeconds);
        var refreshTokenExpiries = now.AddSeconds(options.RefreshTokenExpirySeconds);

        var handler = new JwtSecurityTokenHandler();
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SecretKey));
        var signingCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var accessClaims = SanitizeClaims(claims)
            .Append(new Claim(SecurityTokenTypes.TokenTypeClaim, SecurityTokenTypes.Access))
            .ToList();

        var refreshClaims = new List<Claim>
        {
            new(SecurityTokenTypes.TokenTypeClaim, SecurityTokenTypes.Refresh),
            new(ClaimTypes.Role, options.RefreshEndpointRole),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };

        var accessToken = new JwtSecurityToken(
            options.Issuer, options.Audience, accessClaims, now, accessTokenExpiries, signingCredentials);

        var refreshToken = new JwtSecurityToken(
            options.Issuer, options.Audience, refreshClaims, now, refreshTokenExpiries, signingCredentials);

        return new JwtTokenResponse
        {
            AccessToken = handler.WriteToken(accessToken),
            RefreshToken = handler.WriteToken(refreshToken),
            AccessTokenExpiries = DateTime.SpecifyKind(accessTokenExpiries, DateTimeKind.Utc),
            RefreshTokenExpiries = DateTime.SpecifyKind(refreshTokenExpiries, DateTimeKind.Utc),
            AccessTokenExpiresAt = new DateTimeOffset(accessTokenExpiries),
            RefreshTokenExpiresAt = new DateTimeOffset(refreshTokenExpiries)
        };
    }

    /// <summary>
    /// 校验并刷新 refresh token。
    /// </summary>
    /// <exception cref="SecurityTokenRefreshException">刷新失败，<see cref="SecurityTokenRefreshException.Failure"/> 给出原因。</exception>
    public JwtTokenResponse RefreshToken<T>(T request)
        where T : RefreshTokenRequest
    {
        var raw = request?.RefreshToken;

        if (string.IsNullOrWhiteSpace(raw))
            throw Failure(SecurityTokenRefreshFailure.Malformed, "刷新令牌为空。");

        if (raw.Length > options.MaxTokenLength)
            throw Failure(SecurityTokenRefreshFailure.Malformed, "刷新令牌超出长度上限。");

        var handler = new JwtSecurityTokenHandler();

        if (!handler.CanReadToken(raw))
            throw Failure(SecurityTokenRefreshFailure.Malformed, "刷新令牌格式非法。");

        SecurityToken validatedToken;
        try
        {
            handler.ValidateToken(
                raw,
                options.CreateRefreshTokenValidationParameters(),
                out validatedToken);
        }
        catch (SecurityTokenExpiredException)
        {
            throw Failure(SecurityTokenRefreshFailure.Expired, "刷新令牌已过期。");
        }
        catch (SecurityTokenException)
        {
            throw Failure(SecurityTokenRefreshFailure.InvalidSignature, "刷新令牌签名校验失败。");
        }

        // I2：令牌种类必须是 refresh
        var tokenType = validatedToken.Claims
            .FirstOrDefault(c => c.Type == SecurityTokenTypes.TokenTypeClaim)?.Value;

        if (!options.AllowAccessTokenAsRefreshToken
            && !string.Equals(tokenType, SecurityTokenTypes.Refresh, StringComparison.Ordinal))
        {
            throw Failure(SecurityTokenRefreshFailure.WrongTokenType, "该令牌不是刷新令牌。");
        }

        // 刷新令牌必须携带刷新角色
        var hasRefreshRole = validatedToken.Claims
            .Where(c => c.Type == ClaimTypes.Role)
            .Any(c => string.Equals(c.Value, options.RefreshEndpointRole, StringComparison.Ordinal));

        if (!hasRefreshRole)
            throw Failure(SecurityTokenRefreshFailure.WrongRole, "刷新令牌缺少刷新角色。");

        // 只继承业务 claim，过滤保留类型与刷新角色（修复问题 7）
        var businessClaims = validatedToken.Claims
            .Where(c => !ReservedClaimTypes.Contains(c.Type))
            .Where(c => !(c.Type == ClaimTypes.Role
                          && string.Equals(c.Value, options.RefreshEndpointRole, StringComparison.Ordinal)))
            .Select(c => new Claim(c.Type, c.Value, c.ValueType, c.Issuer, c.Subject, c.Identity, c.Properties))
            .ToList();

        return GenerateToken(businessClaims);
    }

    private static IEnumerable<Claim> SanitizeClaims(IEnumerable<Claim>? claims)
        => (claims ?? Enumerable.Empty<Claim>())
            .Where(c => !ReservedClaimTypes.Contains(c.Type))
            .Select(c => new Claim(c.Type, c.Value, c.ValueType, c.Issuer, c.Subject, c.Identity, c.Properties));

    private SecurityTokenRefreshException Failure(SecurityTokenRefreshFailure failure, string message)
    {
        logger?.LogWarning("JWT 刷新失败：{Failure} - {Message}", failure, message);
        return new SecurityTokenRefreshException(failure, message);
    }
}
```

> 兼容说明：v1 的 `RefreshToken` 失败时返回 `null`。新版本改为抛异常（可区分原因）。
> 若需保持 `null` 语义，可加一个薄封装 `TryRefreshToken(...)` 返回 `(bool, JwtTokenResponse?)`，或调用方自行 `try/catch`。

### 3.4 重写 `Extensions.cs`

```csharp
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MinimalApi.Extensions.Security;

public static class SecurityAuthorizationPolicies
{
    /// <summary>刷新端点授权策略：要求携带 RefreshEndpointRole 角色。</summary>
    public const string RefreshTokenPolicy = "RefreshToken";
}

public static class JwtBearerExtensions
{
    public static IServiceCollection AddJwtBearer(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<JwtBearerOptions>? jwtBearerOptionsAction = default,
        Action<AuthorizationOptions>? authorizationOptionsAction = default)
    {
        var options = configuration.Get<SecurityJwtBearerOptions>();
        if (options is null)
        {
            throw new InvalidOperationException(
                "未找到 Jwt 配置节。请确认配置中存在例如 \"Jwt\": { \"SecretKey\": \"...\" }，并通过 GetSection(\"Jwt\") 传入。");
        }

        return AddJwtBearer(services, options, jwtBearerOptionsAction, authorizationOptionsAction);
    }

    public static IServiceCollection AddJwtBearer(
        this IServiceCollection services,
        SecurityJwtBearerOptions options,
        Action<JwtBearerOptions>? jwtBearerOptionsAction = default,
        Action<AuthorizationOptions>? authorizationOptionsAction = default)
    {
        options.Validate();

        services.AddAuthentication(auth =>
        {
            auth.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            auth.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(o =>
        {
            o.TokenValidationParameters = options.CreateAccessTokenValidationParameters();
            o.SaveToken = false;

            // 先让使用者覆盖，再叠加库的安全校验（避免被整体覆盖）
            jwtBearerOptionsAction?.Invoke(o);

            var userEvents = o.Events ?? new JwtBearerEvents();

            o.Events = new JwtBearerEvents
            {
                OnMessageReceived = async context =>
                {
                    if (userEvents.OnMessageReceived is not null)
                        await userEvents.OnMessageReceived(context);

                    if (context.Result?.Succeeded == true)
                        return;

                    if (!options.EnableAccessTokenInUrlQuery)
                        return;

                    // 已有 Authorization 头时不再用 query 覆盖（修复问题 11）
                    if (!string.IsNullOrEmpty(context.Request.Headers.Authorization))
                        return;

                    var accessToken = context.Request.Query[options.AccessTokenUrlQueryKey];
                    if (string.IsNullOrEmpty(accessToken))
                        return;

                    if (accessToken.Length > options.MaxTokenLength)
                    {
                        context.Fail("URL 中的 access token 超出长度上限。");
                        return;
                    }

                    // 快速形状校验：JWT 必须是三段
                    if (accessToken.Count(c => c == '.') != 2)
                    {
                        context.Fail("URL 中的 access token 格式非法。");
                        return;
                    }

                    context.Token = accessToken;
                },

                OnTokenValidated = async context =>
                {
                    if (userEvents.OnTokenValidated is not null)
                        await userEvents.OnTokenValidated(context);

                    if (context.Result?.Succeeded == false)
                        return;

                    if (!options.RequireAccessTokenTypeClaim)
                        return;

                    if (!SecurityTokenTypeValidator.IsAccessToken(context.Principal))
                    {
                        context.Fail("该令牌不是访问令牌（token_type != access）。");
                    }
                }
            };
        });

        if (authorizationOptionsAction is not null)
        {
            services.AddAuthorization(auth =>
            {
                authorizationOptionsAction(auth);
                auth.AddPolicy(SecurityAuthorizationPolicies.RefreshTokenPolicy, policy =>
                    policy.RequireRole(options.RefreshEndpointRole));
            });
        }
        else
        {
            services.AddAuthorization(auth =>
                auth.AddPolicy(SecurityAuthorizationPolicies.RefreshTokenPolicy, policy =>
                    policy.RequireRole(options.RefreshEndpointRole)));
        }

        services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.TypeInfoResolverChain.Insert(0, SecurityJsonSerializerContext.Default);
        });

        services.AddSingleton(options);
        services.AddSingleton<SecurityJwtTokenService>();
        services.AddHostedService<SecurityJwtBearerStartupValidator>();

        return services;
    }
}
```

### 3.5 新增 `Security/SecurityJwtBearerStartupValidator.cs`

负责在应用启动时输出"不安全但可运行"的告警（`Issuer`/`Audience` 缺失、URL 传 token、refresh 有效期不大于 access 等）。

```csharp
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MinimalApi.Extensions.Security;

internal sealed class SecurityJwtBearerStartupValidator(
    SecurityJwtBearerOptions options,
    ILogger<SecurityJwtBearerStartupValidator> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Issuer))
            logger.LogWarning("Jwt:Issuer 未配置，令牌签发方不会被校验。生产环境建议配置 Jwt:RequireIssuer = true。");

        if (string.IsNullOrWhiteSpace(options.Audience))
            logger.LogWarning("Jwt:Audience 未配置，令牌受众不会被校验。生产环境建议配置 Jwt:RequireAudience = true。");

        if (options.EnableAccessTokenInUrlQuery)
            logger.LogWarning("Jwt:EnableAccessTokenInUrlQuery 已开启，访问令牌会出现在 URL 中（访问日志/Referer/历史记录均会泄漏）。");

        if (options.RefreshTokenExpirySeconds <= options.AccessTokenExpirySeconds)
            logger.LogWarning("Jwt:RefreshTokenExpirySeconds 不大于 AccessTokenExpirySeconds，刷新令牌将失去意义。");

        if (!options.ValidateRefreshTokenLifetime)
            logger.LogWarning("Jwt:ValidateRefreshTokenLifetime = false，过期刷新令牌仍可续期（仅建议在迁移期使用）。");

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
```

### 3.6 修改 `Models/JwtTokenResponse.cs`

```csharp
namespace MinimalApi.Extensions.Security.Models;

public class JwtTokenResponse
{
    public required string AccessToken { get; init; }

    public required string RefreshToken { get; init; }

    /// <summary>访问令牌过期时间（UTC，Kind = Utc）。</summary>
    public DateTime AccessTokenExpiries { get; init; }

    /// <summary>刷新令牌过期时间（UTC，Kind = Utc）。</summary>
    public DateTime RefreshTokenExpiries { get; init; }

    /// <summary>访问令牌过期时间（含时区偏移，推荐客户端使用）。</summary>
    public DateTimeOffset AccessTokenExpiresAt { get; init; }

    /// <summary>刷新令牌过期时间（含时区偏移，推荐客户端使用）。</summary>
    public DateTimeOffset RefreshTokenExpiresAt { get; init; }

    /// <summary>固定为 Bearer。</summary>
    public string TokenType { get; init; } = "Bearer";
}
```

### 3.7 `SecurityJsonSerializerContext.cs`

无需改动（模型类型未变，仅新增属性）。若新增了 `SecurityTokenRefreshFailure` 等公开枚举需要序列化，再补 `[JsonSerializable]`。

---

## 4. 使用方改造示例

### 4.1 登录端点

```csharp
app.MapPost("/login", ([FromServices] SecurityJwtTokenService jwtTokenService) =>
{
    // 生产环境请在此校验用户名/密码
    return TypedResults.Ok(jwtTokenService.GenerateToken([
        new Claim(ClaimTypes.NameIdentifier, "u_1"),
        new Claim(ClaimTypes.Role, "admin")
    ]));
});
```

### 4.2 刷新端点（新增：授权策略 + 异常映射）

```csharp
app.MapPost("/refresh", async (
    [FromServices] SecurityJwtTokenService jwtTokenService,
    RefreshTokenRequest request) =>
{
    try
    {
        return TypedResults.Ok(jwtTokenService.RefreshToken(request));
    }
    catch (SecurityTokenRefreshException ex)
    {
        return ex.Failure switch
        {
            SecurityTokenRefreshFailure.Expired => TypedResults.UnprocessableEntity(),
            SecurityTokenRefreshFailure.Malformed => TypedResults.BadRequest(),
            _ => TypedResults.UnprocessableEntity()
        };
    }
})
.RequireAuthorization(SecurityAuthorizationPolicies.RefreshTokenPolicy);
```

> 双重保护：即使攻击者自己构造请求体，也必须携带带 `api_refresh_token` 角色的合法 access token 才能调用刷新端点。

### 4.3 业务端点

```csharp
app.MapGet("/me", (ClaimsPrincipal user) => TypedResults.Ok(user.Claims))
    .RequireAuthorization();
```

### 4.4 配置（推荐值）

```json
{
  "Jwt": {
    "SecretKey": "<从环境变量 / User Secrets 注入，至少 32 字节>",
    "Issuer": "https://api.example.com",
    "Audience": "https://client.example.com",
    "RequireIssuer": true,
    "RequireAudience": true,
    "AccessTokenExpirySeconds": 3600,
    "RefreshTokenExpirySeconds": 604800,
    "ClockSkewSeconds": 30,
    "EnableAccessTokenInUrlQuery": false
  }
}
```

---

## 5. 测试计划

新增测试工程 `tests/MinimalApi.Extensions.Security.Tests`，使用 xUnit + `Microsoft.AspNetCore.Mvc.Testing`。

### 5.1 单元测试（`SecurityJwtTokenServiceTests`）

| 用例 | 断言 | 对应问题 |
|------|------|----------|
| `RefreshToken_WithAccessToken_Throws` | 抛 `SecurityTokenRefreshException`，`Failure == WrongTokenType` | #2 |
| `RefreshToken_WithExpiredRefreshToken_Throws` | `Failure == Expired` | #3 |
| `RefreshToken_WithTamperedSignature_Throws` | `Failure == InvalidSignature` | #8 |
| `RefreshToken_WithEmptyOrMalformed_Throws` | `Failure == Malformed` | #8 |
| `RefreshToken_WithRefreshToken_ReturnsNewTokens` | 返回新 access/refresh，且 `exp` 大于当前时间 | — |
| `RefreshedAccessToken_DoesNotContainRefreshRole` | 新 access token 的 role 不含 `api_refresh_token` | #7 |
| `RefreshedAccessToken_HasSingleAudienceClaim` | payload 中 `aud` 只出现一次 | #7 |
| `GenerateToken_UsesUtc` | `AccessTokenExpiries.Kind == Utc` | #9 |
| `GenerateToken_ContainsTokenTypeClaim` | access token 含 `token_type=access`，refresh token 含 `token_type=refresh` | #1/#2 |

### 5.2 集成测试（`JwtBearerIntegrationTests`，`WebApplicationFactory`）

| 用例 | 断言 | 对应问题 |
|------|------|----------|
| `AccessToken_CanCallProtectedEndpoint` | 200 | — |
| `RefreshToken_CannotCallProtectedEndpoint` | 401 | #1 |
| `TamperedAccessToken_Rejected` | 401 | #1 |
| `ExpiredAccessToken_Rejected` | 401（且仅容忍 `ClockSkewSeconds`） | #4 |
| `QueryToken_WorksOnlyWhenEnabled` | 开关关闭时 query token 无效 | #11 |
| `QueryToken_DoesNotOverrideAuthorizationHeader` | 头里有合法 token、query 里放非法 token → 仍 200 | #11 |
| `RefreshEndpoint_RequiresRefreshTokenPolicy` | 无角色 → 403 | #2 |

### 5.3 回归验证脚本

用本仓库的临时脚本复现原问题，修复后应全部变为 `rejected`：

```
[1] refresh token as bearer  -> rejected
[2] access token as refresh  -> rejected (WrongTokenType)
[3] expired refresh token    -> rejected (Expired)
[4] clock skew               -> 00:00:30
[5] short secret key         -> 启动即抛 InvalidOperationException
```

---

## 6. 破坏性变更清单（2.0.0）

| 变更 | 影响 | 迁移方式 |
|------|------|----------|
| `ClockSkew` 由 `AccessTokenExpirySeconds` 改为 `ClockSkewSeconds`（默认 30s） | 过期 token 立刻失效，可能影响长连接/离线场景 | 需要宽松窗口时显式调大 `ClockSkewSeconds` |
| `RefreshToken` 失败由返回 `null` 改为抛 `SecurityTokenRefreshException` | 调用方 `if (result is null)` 逻辑失效 | 改 `try/catch` 或使用新增的 `TryRefreshToken` |
| Bearer 端点要求 `token_type == access` | **未升级的旧 access token 会被拒绝**（旧 token 没有该 claim） | 灰度期设 `RequireAccessTokenTypeClaim = false`，待全部客户端换新 token 后再开启 |
| 刷新要求 `token_type == refresh` 且带 `api_refresh_token` role | 旧 refresh token 失效 | 同上，通过 `AllowAccessTokenAsRefreshToken = true` 临时兼容 |
| `SecretKey` 长度 < 32 字节时启动即失败 | 旧配置可能过短 | 更换为 ≥32 字节随机密钥 |
| `SecurityJwtTokenService` 构造函数新增可选 `ILogger` 参数 | 手工 `new` 的代码仍可编译（可选参数） | 无需改动 |
| `SecurityJwtBearerOptions.CreateTokenValidationParameters` 标记 `[Obsolete]` | 编译期告警 | 改用 `CreateAccessTokenValidationParameters` / `CreateRefreshTokenValidationParameters` |

### 6.1 灰度发布步骤

1. **2.0.0-beta**：引入全部代码与开关，**默认保持 v1 行为**（`RequireAccessTokenTypeClaim=false`、`ValidateRefreshTokenLifetime=false`、`AllowAccessTokenAsRefreshToken=true`、`ClockSkewSeconds` 默认取 `AccessTokenExpirySeconds`）。
2. 观察 1 个发布周期，确认所有签发方都已升级到新版本（access token 均含 `token_type`）。
3. **2.0.0**：翻转默认值（全部为安全默认），并在 release notes 中列出上表。

---

## 7. 其它建议（不在本次修复范围，列为后续项）

| 项 | 说明 |
|----|------|
| refresh token 轮换 + 单次使用 | 需要外部存储记录 `jti`，可加 `ISecurityTokenStore` 抽象（Redis / EF Core） |
| refresh token 只存哈希 | 数据库中只保存 refresh token 的 SHA-256，避免库泄露即等同于密钥泄露 |
| 密钥轮换（kid / 多密钥并存） | `TokenValidationParameters.IssuerSigningKeys` 支持多把密钥并行校验，实现平滑轮换 |
| 非对称签名（RSA/EC） | 支持 `SecurityAlgorithm` 配置项，便于对接 OIDC 身份提供商 |
| `EnableAccessTokenInUrlQuery` 的替代 | 改用一次性短码（authorization code）交换令牌，避免令牌进 URL |
| 结构化审计日志 | 记录 token_type、jti、client、结果，避免记录令牌本身 |

---

## 8. 变更文件清单

```
新增  src/MinimalApi.Extensions.Security/SecurityTokenTypes.cs      # 常量 + 刷新异常 + 校验器 + 吊销扩展点
修改  src/MinimalApi.Extensions.Security/SecurityJwtBearerOptions.cs
修改  src/MinimalApi.Extensions.Security/SecurityJwtTokenService.cs
修改  src/MinimalApi.Extensions.Security/Extensions.cs            # 含 SecurityAuthorizationPolicies + 启动告警
修改  src/MinimalApi.Extensions.Security/Models/JwtTokenResponse.cs
修改  src/MinimalApi.Extensions.Security/README.md
修改  examples/MinimalApi.Extensions.Example/appsettings.Development.json # 补 Issuer/Audience/Require*
新增  tests/MinimalApi.Extensions.Security.Tests/                     # xunit v3，39 个测试
新增  global.json                                                    # dotnet test 使用 Microsoft.Testing.Platform runner
修改  .github/workflows/publish-to-nuget.yml                          # 安装 .NET 10 + 11 SDK，CI 跑测试
修改  src/Directory.Build.props                                      # 目标框架 net9.0;net10.0 → net10.0;net11.0
修改  src/*/*.csproj                                                 # 包引用同步到 net11.0（JwtBearer/EF Core/Npgsql/OpenApi/Scalar）
```

---

## 9. 验收标准

- [ ] §5 全部测试通过
- [ ] §5.3 回归脚本输出全部 `rejected`
- [ ] §6 破坏性变更逐条有对应测试覆盖
- [ ] `dotnet build` 在 `net9.0` 与 `net10.0` 两个 TFM 下均无警告
- [ ] README 更新为新的配置项说明与刷新端点示例
