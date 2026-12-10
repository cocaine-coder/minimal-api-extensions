## MinimalApi.Extensions.Cache.Npgsql

用 **PostgreSQL 当 Redis 用的分布式缓存**：基于 Npgsql 直接读写一张缓存表，实现微软标准接口 `IDistributedCache`（`Microsoft.Extensions.Caching.Abstractions`）。

已经在使用 `AddStackExchangeRedis` / `AddDistributedMemoryCache` 的项目，只需要把注册这一行换掉，业务代码里的 `GetAsync` / `SetAsync` / `RemoveAsync` 等全部原样可用，**不需要引入 Redis 服务器**。

> 纯 Npgsql 实现（无 EF Core 依赖），SQL 全部在数据库端用 `now()` 计算过期时间，多实例部署不受应用时钟偏差影响。

### 安装
```shell
dotnet add package MinimalApi.Extensions.Cache.Npgsql
```

### 使用

把原来的 Redis 注册替换掉即可：

```csharp
// builder.Services.AddStackExchangeRedis("redis://localhost");
builder.Services.AddNpgsqlCache("Host=localhost;Database=mydb;Username=postgres;Password=postgres");
```

业务代码无感知：

```csharp
app.MapGet("/cat/{id}", async (int id, IDistributedCache cache) =>
{
    var bytes = await cache.GetAsync($"cat:{id}");
    if (bytes is not null) return TypedResults.Ok(JsonSerializer.Deserialize<Cat>(bytes));

    var cat = await db.Cats.FindAsync(id);
    await cache.SetAsync($"cat:{id}", JsonSerializer.SerializeToUtf8Bytes(cat),
        new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(10) });
    return TypedResults.Ok(cat);
});
```

### 配置

```csharp
builder.Services.AddNpgsqlCache("Host=localhost;Database=mydb;Username=postgres;Password=postgres", options =>
{
    options.SchemaName = "cache";          // 默认 cache
    options.TableName = "cache_entry";     // 默认 cache_entry
    options.AutoCreateTable = true;        // 默认 true，首次使用时自动 CREATE SCHEMA/TABLE/INDEX IF NOT EXISTS
    options.UseUnloggedTable = false;      // 默认 false；true 时建 UNLOGGED 表，跳过 WAL 写入吞吐约 2-3 倍
    options.EnableExpiredCleanup = true;   // 默认 true，后台服务定期删除过期行；false 则停止定期清理
    options.CleanupInterval = TimeSpan.FromMinutes(1);  // 清理周期，默认 1 分钟
    options.CleanupBatchSize = 10000;      // 每条 DELETE 最多删除的行数，默认 10000
});
```

选项走标准 `IOptions<NpgsqlCacheOptions>` 管道，可继续叠加 `services.Configure<NpgsqlCacheOptions>(builder.Configuration.GetSection("Cache"))` 从配置文件绑定。校验在应用启动时执行（连接串必填、schema/表名只允许字母数字下划线），配置错误直接启动失败，不会拖到第一次用缓存。

### 缓存表结构

`AutoCreateTable = true` 时自动创建；关掉的话需要自己执行建表 SQL：

```sql
CREATE SCHEMA IF NOT EXISTS cache;
CREATE TABLE IF NOT EXISTS cache.cache_entry (
    cache_id            text PRIMARY KEY,     -- 缓存 key
    value               bytea NOT NULL,       -- 缓存内容
    expires_at          timestamptz,          -- 实际过期时间（NULL = 永不过期）
    absolute_expires_at timestamptz,          -- 绝对过期上限（滑动刷新不会越过它）
    sliding_seconds     double precision      -- 滑动过期时长（秒）
);
CREATE INDEX IF NOT EXISTS ix_cache_entry_expires_at
    ON cache.cache_entry (expires_at) WHERE expires_at IS NOT NULL;
```

### 过期语义（与 Redis 一致）

| DistributedCacheEntryOptions | 行为 |
| - | - |
| `AbsoluteExpiration` / `AbsoluteExpirationRelativeToNow` | 到期即失效，两者同时设置取更早的 |
| `SlidingExpiration` | 每次读取自动续期 `now() + sliding` |
| 绝对 + 滑动 | 续期不会超过绝对上限（`LEAST(absolute, now() + sliding)`） |
| 都不设置 | 永不过期 |

过期数据两道清理：读取命中过期行时**惰性删除**（带 `expires_at <= now()` 条件，不会误删并发刚写入的新值）；后台服务**定期分批删除**从未被再次访问的死数据（`FOR UPDATE SKIP LOCKED`，多实例并发清理互不阻塞，失败只记日志不抛异常）。

### 注意事项

- **只支持异步 API**。Npgsql 本身没有同步 API，`Get` / `Set` / `Remove` / `Refresh` 会抛 `NotSupportedException`（与微软官方 SqlServer 缓存实现行为一致），请用 `*Async` 版本。
- 适合中小吞吐场景（每秒几千次以内的读；每次读写都是数据库往返 + 连接池），高吞吐热点缓存仍建议 Redis。
- **`UseUnloggedTable` 的代价**：UNLOGGED 表在数据库崩溃/重启后被清空，且数据不会复制到流复制只读副本。纯缓存场景（丢了就是 miss，回源即可）收益明显；但如果这个 `IDistributedCache` 同时承载了 ASP.NET Core session 或 DataProtection 密钥环，**不要开**——密钥环丢失会导致已签发的 cookie/token 全部失效。选项只影响建表，已有表可手动 `ALTER TABLE ... SET UNLOGGED` 转换。
- 每个操作使用一条独立连接（走 Npgsql 内置连接池），事务隔离为默认级别，`Get` 的"读 + 续期"不保证原子性——这是缓存语义下的可容忍竞态。
- 目标框架：`net10.0` / `net11.0`，对应引用 Npgsql 10.x / 11.x。
