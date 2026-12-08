using System.Text.Json.Serialization;
using MinimalApi.Extensions.Security.Models;
using MinimalApi.Template.Configuration;
using MinimalApi.Template.Endpoints;

namespace MinimalApi.Template.Infrastructure;

// 源生成 JSON 元数据：登记的类型走源生成序列化（启动期少反射、JSON 层 AOT 就绪），
// 未登记的类型回退默认反射解析器（Program 里用 Insert(0,...) 保留解析链），不会运行时报错。
// 范围仅限 JSON 序列化层：EFCore 等暂不追求 AOT，不开 PublishAot。
// 注意：新增端点出入参类型时需在此登记，否则该类型走反射路径。
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(NoteRequest))]
[JsonSerializable(typeof(DemoCacheEntry))]
[JsonSerializable(typeof(JwtTokenResponse))]
[JsonSerializable(typeof(RefreshTokenRequest))]
[JsonSerializable(typeof(StorageConfiguration))]
public partial class AppJsonSerializerContext : JsonSerializerContext;
