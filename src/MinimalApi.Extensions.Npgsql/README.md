## MinimalApi.Extensions.Npgsql

用 **PostgreSQL 替代 Redis / 消息中间件**的一组基础设施，纯 Npgsql 实现（无 EF Core 依赖），同一连接串搞定三件事：

| 能力 | 入口 | 对标 |
| - | - | - |
| 分布式缓存 | `AddNpgsqlCache(...)` → `IDistributedCache` | Redis（`AddStackExchangeRedis` 平替） |
| 任务队列（竞争消费） | `AddNpgsqlMessageQueue(...)` → `IWorkQueue` | SQS / RabbitMQ work queue |
| 事件总线（持久 pub/sub） | 同上 → `IEventBus` | Kafka topic（简化版） |

> 全部仅异步 API、标准 `IOptions<T>` 管道、启动即校验、自动建表。目标框架 `net10.0` / `net11.0`。

### 安装
```shell
dotnet add package MinimalApi.Extensions.Npgsql
```

---

### 一、分布式缓存（`MinimalApi.Extensions.Npgsql.Cache`）

实现微软标准接口 `IDistributedCache`，业务代码里的 `GetAsync/SetAsync/RemoveAsync` 原样可用：

```csharp
// builder.Services.AddStackExchangeRedis("redis://localhost");
builder.Services.AddNpgsqlCache("Host=localhost;Database=mydb;Username=...;Password=...");
```

```csharp
builder.Services.AddNpgsqlCache(connectionString, options =>
{
    options.SchemaName = "cache";          // 默认 cache
    options.TableName = "cache_entry";     // 默认 cache_entry
    options.AutoCreateTable = true;        // 首次使用自动 CREATE SCHEMA/TABLE/INDEX IF NOT EXISTS
    options.UseUnloggedTable = false;      // true 时建 UNLOGGED 表，跳过 WAL 写入吞吐约 2-3 倍
    options.EnableExpiredCleanup = true;   // 后台服务定期删除过期行；false 则停止定期清理
    options.CleanupInterval = TimeSpan.FromMinutes(1);
    options.CleanupBatchSize = 10000;
});
```

**过期语义（与 Redis 一致）**：`AbsoluteExpiration(_RelativeToNow)` 到期失效（两者同设取更早）；`SlidingExpiration` 每次读取续期；绝对+滑动时续期不越过绝对上限（`LEAST`）；都不设则永不过期。过期行两道清理：读取命中时**惰性删除**（带 `expires_at <= now()` 守卫，不误删并发新值）+ 后台**分批删除**（`FOR UPDATE SKIP LOCKED`，多实例互不阻塞）。

**表结构**（`AutoCreateTable = true` 自动创建）：

```sql
CREATE TABLE cache.cache_entry (
    cache_id            text PRIMARY KEY,
    value               bytea NOT NULL,
    expires_at          timestamptz,          -- NULL = 永不过期
    absolute_expires_at timestamptz,          -- 滑动刷新不越过它
    sliding_seconds     double precision
);
```

**与 HybridCache 配合**：`AddNpgsqlCache` 后直接 `AddHybridCache()`，L2 自动挂到 PostgreSQL；对象序列化由 HybridCache 的 `IHybridCacheSerializer<T>` / `AddSerializerFactory` 负责，本包只搬 `byte[]`。

**`UseUnloggedTable` 的代价**：UNLOGGED 表在数据库崩溃/重启后被清空，且不复制到流复制只读副本。纯缓存场景（丢了就是 miss）收益明显；但如果这个 `IDistributedCache` 同时承载 ASP.NET Core session 或 DataProtection 密钥环，**不要开**。选项只影响建表，已有表可 `ALTER TABLE ... SET UNLOGGED` 转换。

---

### 二、任务队列 + 事件总线（`MinimalApi.Extensions.Npgsql.MessageQueue`）

```csharp
builder.Services.AddNpgsqlMessageQueue("Host=localhost;Database=mydb;Username=...;Password=...");
```

**竞争消费（任务队列）**：

```csharp
var queue = app.Services.GetRequiredService<IWorkQueue>();
await queue.EnqueueAsync("emails", new EmailJob("a@b.c", "hello"));   // 可选 delay:/maxAttempts:/visibilityTimeout:

var batch = await queue.ReceiveAsync<EmailJob>("emails", maxCount: 10);  // SKIP LOCKED 原子领取
foreach (var item in batch)
{
    try { await SendAsync(item.Message); await queue.CompleteAsync(item.Id); }
    catch { /* 不 ACK，visibility 到期自动重投 */ }
}
```

**发布订阅（领域事件）**：

```csharp
var bus = app.Services.GetRequiredService<IEventBus>();
await bus.PublishAsync("order.created", new OrderCreated(orderId));   // INSERT + pg_notify 同一条语句

await bus.SubscribeAsync("order.created", "inventory-service",        // 宿主在 BackgroundService 里
    async (evt, ct) => await DeductStock(evt.OrderId, ct), stoppingToken);
```

```csharp
builder.Services.AddNpgsqlMessageQueue(connectionString, options =>
{
    options.SchemaName = "mq";                               // 默认 mq，自动建表
    options.DefaultVisibilityTimeout = TimeSpan.FromSeconds(30);
    options.DefaultMaxAttempts = 3;                          // 超次数进死信（status=3，保留在表里）
    options.EventRetention = TimeSpan.FromDays(7);           // 事件日志保留时长，后台定期清理
    options.SubscribeBatchSize = 32;
    options.SubscribePollInterval = TimeSpan.FromSeconds(5); // 无 NOTIFY 时的兜底轮询
    options.EnableCleanup = true;
    options.Serializer = null;                               // 默认 System.Text.Json；AOT 传源生成上下文
});
```

**语义与保证**：

| | IWorkQueue | IEventBus |
| - | - | - |
| 投递 | 每轮恰好一个 worker | 每个订阅者各一份（各自游标） |
| 保证 | at-least-once（handler 需幂等） | at-least-once（游标在 handler 成功后推进） |
| 失败 | 不 Complete → visibility 到期重投；超次数进死信 | handler 异常 → 游标不动，暂停一个轮询周期后重试 |
| 毒消息 | 反序列化失败自动进死信，不堵队列 | 反序列化失败跳过并记日志，不堵主题 |
| 延迟消息 | `EnqueueAsync(delay: ...)` | — |
| 新订阅者 | — | 从"现在"开始，不回放历史（要回放手动置 `last_id=0`） |
| 取消 | — | `SubscribeAsync` 在 token 取消时**优雅返回** |

表结构：`mq.message`（status: 0 ready / 1 in-flight / 3 dead）、`mq.event`（append-only）、`mq.subscription`（每订阅者游标）。NOTIFY 只当叫醒铃，**表才是事实源**——通知丢了靠轮询兜底，语义不变。

---

### 注意事项

- **Outbox**：要求"业务落库与消息发布原子"时，把对 `mq.event/mq.message` 的 INSERT 放进业务事务（同库连接）；`PublishAsync` 走独立连接。
- 事件清理按保留时长删除，**落后超过 EventRetention 的订阅者会丢积压**。
- 订阅循环占用一条专用连接（LISTEN 是会话状态）；经 PgBouncer **事务池代理时 LISTEN 失效**（轮询仍可用），订阅端请直连。
- 吞吐预期：缓存单读 ~0.3–1ms；队列批量消费 1–5 万 msg/s 量级。更高吞吐或亚毫秒投递请上专业中间件。
- 同步 `IDistributedCache` 方法抛 `NotSupportedException`（Npgsql 无同步 API，与微软 SqlServer 缓存实现一致）。
