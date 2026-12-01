## MinimalApi.Extensions.Security

基于 `JwtBearer` 生成 `AccessToken` 及 `RefreshToken`

> ⚠️ 2.0.0 安全加固：修复了「RefreshToken 可当作 AccessToken 使用」「AccessToken 可当作 RefreshToken 使用」「过期 RefreshToken 仍可续期」「ClockSkew 容忍窗口默认 1 小时」等问题。
> 详细设计与迁移说明见 [SECURITY-HARDENING.md](./SECURITY-HARDENING.md)。

### 安装
```shell
dotnet add package MinimalApi.Extensions.Security
```

### 配置

```csharp
builder.Services.AddJwtBearer(new SecurityJwtBearerOptions()
{
    // 必填，至少 32 字节（HMAC-SHA256 要求 256 bit），启动时会校验
    SecretKey = "1234567890qwertyuiopasdfghjklzxcvbnm",

    // 以下选填
    Issuer = "http://localhost:5000",
    Audience = "http://localhost:5000",

    // 生产环境建议开启：未配置 Issuer/Audience 时启动直接抛异常
    RequireIssuer = false,
    RequireAudience = false,

    AccessTokenExpirySeconds = 10 * 60,            // 默认3600
    RefreshTokenExpirySeconds = 7 * 24 * 60 * 60,   // 默认7200
    ClockSkewSeconds = 30,                          // 默认30（1.x 误用 AccessTokenExpirySeconds，默认3600）

    EnableAccessTokenInUrlQuery = false,            // 默认false  启用url中获取accesstoken（有泄漏风险，会输出启动告警）
    AccessTokenUrlQueryKey = "access_token",        // 默认access_token  参数的key
    RefreshEndpointRole = "api_refresh_token",      // 默认api_refresh_token  refreshtoken claim role

    // 安全开关
    RequireAccessTokenTypeClaim = true,             // 默认true  Bearer 端点要求 token_type == access
    ValidateRefreshTokenLifetime = true,            // 默认true  刷新时校验 refresh token 有效期
    AllowAccessTokenAsRefreshToken = false,         // 默认false  1.x 兼容开关，生产环境不要开
    MaxTokenLength = 8192                          // 默认8192
});

// 从配置中读取
builder.Services.AddJwtBearer(builder.Configuration.GetSection("Jwt"));
```

### 使用

```csharp
app.MapPost("login", ([FromServices] SecurityJwtTokenService jwtTokenService) =>
{
    return TypedResults.Ok(jwtTokenService.GenerateToken([
        new Claim("userid", "1")
    ]));
});
```

### 刷新令牌

刷新令牌只能用于刷新，且必须携带 `api_refresh_token` 角色。

```csharp
app.MapPost("refresh", (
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
            SecurityTokenRefreshFailure.Malformed => TypedResults.BadRequest(),
            SecurityTokenRefreshFailure.Expired => TypedResults.UnprocessableEntity(),
            _ => TypedResults.UnprocessableEntity()
        };
    }
});
```

> 注意：刷新端点**不要**加 `.RequireAuthorization(...)`。刷新凭据是请求体里的 refresh token 本身，
> 再要求一个 Bearer 会导致“access token 已过期时无法刷新”的死锁（而 access token 过期恰恰是刷新的主要场景）。

`RefreshToken` 失败时抛出 `SecurityTokenRefreshException`，可通过 `Failure` 区分原因：
`Malformed` / `InvalidSignature` / `Expired` / `WrongTokenType` / `WrongRole` / `Revoked` / `SessionMismatch`。
若需要 1.x 的 `null` 语义，可使用 `TryRefreshToken(request, out var response)`。

#### 三种身份还原方式（按优先级）

| 方式 | 条件 | 行为 | 适用场景 |
|------|------|------|----------|
| 1. 请求携带 access token | `RefreshTokenRequest.AccessToken` 非空 | 从其中读取身份（**只验签，允许已过期**），并要求与 refresh token 的 `sid` 一致 | 客户端同时持有两个令牌；刷新时 access token 往往刚过期 |
| 2. 服务端重新加载 | 注册 `IRefreshTokenClaimsProvider` | 从数据库/缓存重新读取当前用户 claims，返回 `null` 即拒绝刷新 | **生产推荐**：权限变更、封禁、注销即时生效 |
| 3. 无状态回退 | 默认（未注册 provider） | 从 refresh token 内嵌的 claims 还原 | 纯无状态服务，不依赖外部存储 |

> 安全边界：方式 1 的 access token **必须验签**（否则可伪造高权限 claim 提权），且通过 `sid` 做会话绑定，
> 防止“别人的 refresh token + 自己的 access token”跨会话拼接。

### 吊销与版本控制（生产环境）

JWT 本身无状态，**过期不等于吊销**。库提供两个扩展点实现服务端吊销：

```csharp
// 1) 令牌校验器：在每次鉴权 / 刷新时判断令牌是否仍有效
public class MyTokenValidator(IRedisService redis) : ISecurityTokenValidator
{
    public bool IsTokenValid(ClaimsPrincipal principal)
    {
        var sid = principal.FindFirst(JwtRegisteredClaimNames.Sid)?.Value;
        var jti = principal.FindFirst(JwtRegisteredClaimNames.Jti)?.Value;
        if (sid is null || jti is null) return true;

        // 会话已注销 / 令牌在黑名单中 / 用户 token 版本已过期
        return !redis.IsRevoked(sid) && !redis.IsBlacklisted(jti);
    }
}

// 2) 刷新时重新加载用户 claims：权限变更即时生效
public class MyClaimsProvider(IUserService users) : IRefreshTokenClaimsProvider
{
    public IEnumerable<Claim>? GetClaims(ClaimsPrincipal refreshPrincipal)
    {
        var userId = refreshPrincipal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var user = users.Find(userId);
        if (user is null || !user.Enabled) return null;   // null = 拒绝刷新

        return [new Claim(ClaimTypes.NameIdentifier, user.Id), new Claim(ClaimTypes.Role, user.Role)];
    }
}
```

注册（DI 自动注入到 `SecurityJwtTokenService`）：

```csharp
builder.Services.AddSingleton<MyTokenValidator>();
builder.Services.AddSingleton<MyClaimsProvider>();
builder.Services.AddJwtBearer(builder.Configuration.GetSection("Jwt"));
```

配合 `options.EmbedUserClaimsInRefreshToken = false`，refresh token 不再携带用户 claims（更小、更安全），
身份完全由服务端重新加载。

**令牌 claim 说明**

| claim | 含义 |
|-------|------|
| `token_type` | `access` / `refresh`，区分令牌种类 |
| `sid` | 会话 id（同一登录周期内 access/refresh 共用），用于按会话吊销 |
| `jti` | 令牌唯一 id，用于按令牌黑名单 |
| `exp` / `nbf` / `iss` / `aud` | 标准声明 |

### 令牌种类

| 令牌 | claim |
|------|-------|
| AccessToken | `token_type = access` + `sid` + `jti` + 业务 claims |
| RefreshToken | `token_type = refresh` + `role = api_refresh_token` + `sid` + `jti`（+ 可选业务 claims） |

- Bearer 端点会拒绝 `token_type != access` 的令牌（`RequireAccessTokenTypeClaim = true`）
- 刷新端点会拒绝 `token_type != refresh` 的令牌，并要求携带 `RefreshEndpointRole` 角色
- 刷新后的 AccessToken 不会继承刷新角色，且不会重复写入 `exp/aud/iss` 等保留 claim

### 说明
1. 支持 `aot` 编译
2. 出于性能考虑，使用单例注入
3. `SecretKey` 请通过环境变量 / User Secrets 注入，不要提交到版本库
4. 建议同时配置 `Issuer` / `Audience` 并开启 `RequireIssuer` / `RequireAudience`
5. 生产环境建议：access token 有效期 5~15 分钟，refresh token 7~30 天，并注册 `ISecurityTokenValidator` / `IRefreshTokenClaimsProvider`
