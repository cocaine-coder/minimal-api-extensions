using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Options;

namespace MinimalApi.Template.Infrastructure;

// HybridCache 默认序列化器是反射版 STJ：AOT/裁剪下不可用，且不认 ConfigureHttpJsonOptions
// 配置的那份 JsonSerializerOptions（缓存载荷与 HTTP 输出行为不一致）。
// 该工厂让缓存序列化复用 IOptions<JsonOptions>：应用一旦往其中注册源生成
// JsonSerializerContext，缓存序列化自动跟随，从而兼容 AOT。
public class JsonHybridCacheSerializerFactory(IOptions<JsonOptions> jsonOptions)
    : IHybridCacheSerializerFactory
{
    private readonly JsonSerializerOptions _serializerOptions = jsonOptions.Value.SerializerOptions;

    public bool TryCreateSerializer<T>([NotNullWhen(true)] out IHybridCacheSerializer<T>? serializer)
    {
        // string / byte[] 由 HybridCache 内置序列化器处理，不接管
        if (typeof(T) == typeof(string) || typeof(T) == typeof(byte[]))
        {
            serializer = null;
            return false;
        }

        serializer = new JsonHybridCacheSerializer<T>(_serializerOptions);
        return true;
    }
}

public class JsonHybridCacheSerializer<T>(JsonSerializerOptions serializerOptions)
    : IHybridCacheSerializer<T>
{
    public T Deserialize(ReadOnlySequence<byte> source)
    {
        var reader = new Utf8JsonReader(source);
        return JsonSerializer.Deserialize<T>(ref reader, serializerOptions)!;
    }

    public void Serialize(T value, IBufferWriter<byte> target)
    {
        using var writer = new Utf8JsonWriter(target);
        JsonSerializer.Serialize(writer, value, serializerOptions);
    }
}
