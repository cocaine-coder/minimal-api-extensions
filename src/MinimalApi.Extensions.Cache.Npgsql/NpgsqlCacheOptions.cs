using System.Text.RegularExpressions;

namespace MinimalApi.Extensions.Cache.Npgsql;

/// <summary>
/// Options for <see cref="NpgsqlCache"/>, the PostgreSQL-backed <c>IDistributedCache</c>.
/// </summary>
public partial class NpgsqlCacheOptions
{
    private static readonly Regex IdentifierRegex = IdentifierRegexImpl();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex IdentifierRegexImpl();

    /// <summary>
    /// Npgsql connection string used to reach the PostgreSQL database.
    /// </summary>
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>
    /// Schema that holds the cache table. Defaults to <c>cache</c>.
    /// </summary>
    public string SchemaName { get; set; } = "cache";

    /// <summary>
    /// Cache table name. Defaults to <c>cache_entry</c>.
    /// </summary>
    public string TableName { get; set; } = "cache_entry";

    /// <summary>
    /// When true (the default), the schema and table are created on first use
    /// (<c>CREATE ... IF NOT EXISTS</c>). When false, the table must already exist.
    /// </summary>
    public bool AutoCreateTable { get; set; } = true;

    /// <summary>
    /// Creates the cache table as <c>UNLOGGED</c> (skips WAL, roughly 2-3x write throughput).
    /// Defaults to false. Only enable when cache data may safely vanish: an UNLOGGED table is
    /// truncated on crash/restart and its rows are not replicated to read replicas.
    /// Never use it when the cache holds ASP.NET Core sessions or the DataProtection key ring.
    /// Applies only when the table is created; convert an existing table with <c>ALTER TABLE ... SET UNLOGGED</c>.
    /// </summary>
    public bool UseUnloggedTable { get; set; }

    /// <summary>
    /// Whether a background service periodically deletes expired entries. Defaults to true.
    /// </summary>
    public bool EnableExpiredCleanup { get; set; } = true;

    /// <summary>
    /// Interval between expired-entry cleanup passes. Defaults to 1 minute.
    /// </summary>
    public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Maximum rows deleted per cleanup statement. Defaults to 10000.
    /// </summary>
    public int CleanupBatchSize { get; set; } = 10000;

    /// <summary>
    /// Validates the options and returns the fully-quoted table name (e.g. <c>"cache"."cache_entry"</c>).
    /// </summary>
    /// <exception cref="ArgumentException">A required value is missing or an identifier is invalid.</exception>
    public string Validate()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString))
            throw new ArgumentException("ConnectionString is required.", nameof(ConnectionString));

        if (!IdentifierRegex.IsMatch(SchemaName))
            throw new ArgumentException($"SchemaName '{SchemaName}' must be a plain SQL identifier (letters, digits, underscore).", nameof(SchemaName));

        if (!IdentifierRegex.IsMatch(TableName))
            throw new ArgumentException($"TableName '{TableName}' must be a plain SQL identifier (letters, digits, underscore).", nameof(TableName));

        if (CleanupInterval <= TimeSpan.Zero)
            throw new ArgumentException("CleanupInterval must be positive.", nameof(CleanupInterval));

        if (CleanupBatchSize <= 0)
            throw new ArgumentException("CleanupBatchSize must be positive.", nameof(CleanupBatchSize));

        return $"\"{SchemaName}\".\"{TableName}\"";
    }
}
