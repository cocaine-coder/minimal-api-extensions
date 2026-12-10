# MinimalApi.Extensions.Scalar

一些关于 `Scalar` 好用的封装，如 JWT 支持等

## 使用

```
// 内部已经添加了OpenApi
services.AddScalar();

// 内部已经添加了OpenApi
app.MapScalar();
```

## 认证保持

`app.MapScalar()` 默认开启 Scalar 的 `PersistentAuthentication`：认证面板里填的 JWT Bearer token 会存进浏览器 localStorage，**刷新页面不再丢失**，再次访问自动恢复（Scalar 原生默认是不持久化的）。不想要这个行为可用 `app.MapScalar(persistAuthentication: false)` 关闭。

> 注意：token 存在 localStorage 意味着共用这台浏览器的人都能拿到，团队共用的公共文档站建议关掉。