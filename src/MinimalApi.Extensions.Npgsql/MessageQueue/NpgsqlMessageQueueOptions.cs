using System.Text.Json;
using System.Text.RegularExpressions;

namespace MinimalApi.Extensions.Npgsql.MessageQueue;

/// <summary>
/// Options for the PostgreSQL-backed message queue and event bus.
/// </summary>
public partial class NpgsqlMessageQueueOptions
{
    private static readonly Regex IdentifierRegex = IdentifierRegexImpl();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex IdentifierRegexImpl();

    /// <summary>
    /// Npgsql connection string. Required.
    /// </summary>
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>
    /// Schema holding the queue tables. Defaults to <c>mq</c>.
    /// </summary>
    public string SchemaName { get; set; } = "mq";

    /// <summary>
    /// When true (the default), schema and tables are created on first use.
    /// </summary>
    public bool AutoCreateTables { get; set; } = true;

    /// <summary>
    /// How long a received message is hidden from other consumers before redelivery.
    /// Defaults to 30 seconds.
    /// </summary>
    public TimeSpan DefaultVisibilityTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Delivery attempts before a message moves to the dead-letter status. Defaults to 3.
    /// </summary>
    public int DefaultMaxAttempts { get; set; } = 3;

    /// <summary>
    /// How long events are kept for pub/sub replay. Defaults to 7 days.
    /// Subscribers that fall behind this window lose the missed events.
    /// </summary>
    public TimeSpan EventRetention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>
    /// Interval between cleanup passes (old events). Defaults to 5 minutes.
    /// </summary>
    public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Whether the background cleanup service runs. Defaults to true.
    /// </summary>
    public bool EnableCleanup { get; set; } = true;

    /// <summary>
    /// Maximum events fetched per batch by <c>SubscribeAsync</c> loops. Defaults to 32.
    /// </summary>
    public int SubscribeBatchSize { get; set; } = 32;

    /// <summary>
    /// Fallback poll interval for subscriber loops when no NOTIFY arrives. Defaults to 5 seconds.
    /// </summary>
    public TimeSpan SubscribePollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// JSON serializer options; plug a source-generated <c>JsonSerializerContext</c> here for AOT.
    /// Ignored when <see cref="Serializer"/> is set.
    /// </summary>
    public JsonSerializerOptions? JsonSerializerOptions { get; set; }

    /// <summary>
    /// Custom payload serializer; defaults to <see cref="JsonMessageSerializer"/>.
    /// </summary>
    public IMessageSerializer? Serializer { get; set; }

    /// <summary>
    /// Validates the options and returns the fully-quoted schema name (e.g. <c>"mq"</c>).
    /// </summary>
    public string Validate()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString))
            throw new ArgumentException("ConnectionString is required.", nameof(ConnectionString));

        if (!IdentifierRegex.IsMatch(SchemaName))
            throw new ArgumentException($"SchemaName '{SchemaName}' must be a plain SQL identifier (letters, digits, underscore).", nameof(SchemaName));

        if (DefaultVisibilityTimeout <= TimeSpan.Zero)
            throw new ArgumentException("DefaultVisibilityTimeout must be positive.", nameof(DefaultVisibilityTimeout));

        if (DefaultMaxAttempts <= 0)
            throw new ArgumentException("DefaultMaxAttempts must be positive.", nameof(DefaultMaxAttempts));

        if (EventRetention <= TimeSpan.Zero)
            throw new ArgumentException("EventRetention must be positive.", nameof(EventRetention));

        if (CleanupInterval <= TimeSpan.Zero)
            throw new ArgumentException("CleanupInterval must be positive.", nameof(CleanupInterval));

        if (SubscribeBatchSize <= 0)
            throw new ArgumentException("SubscribeBatchSize must be positive.", nameof(SubscribeBatchSize));

        if (SubscribePollInterval <= TimeSpan.Zero)
            throw new ArgumentException("SubscribePollInterval must be positive.", nameof(SubscribePollInterval));

        return $"\"{SchemaName}\"";
    }
}
