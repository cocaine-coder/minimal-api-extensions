using System.Text.Json;

namespace MinimalApi.Extensions.Npgsql.MessageQueue;

/// <summary>
/// Converts messages to/from the <c>bytea</c> payload stored in PostgreSQL.
/// The default implementation is <see cref="JsonMessageSerializer"/>.
/// </summary>
public interface IMessageSerializer
{
    byte[] Serialize<T>(T message);

    T? Deserialize<T>(byte[] payload);
}

/// <summary>
/// System.Text.Json based serializer. For AOT, assign a source-generated
/// <see cref="System.Text.Json.Serialization.JsonSerializerContext"/>.Options to
/// <see cref="NpgsqlMessageQueueOptions.JsonSerializerOptions"/>.
/// </summary>
public sealed class JsonMessageSerializer(JsonSerializerOptions? options) : IMessageSerializer
{
    private readonly JsonSerializerOptions _options = options ?? new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public byte[] Serialize<T>(T message) => JsonSerializer.SerializeToUtf8Bytes(message, _options);

    public T? Deserialize<T>(byte[] payload) => JsonSerializer.Deserialize<T>(payload, _options);
}
