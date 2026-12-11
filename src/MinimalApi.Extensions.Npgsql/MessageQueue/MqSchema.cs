using Npgsql;
using System.Collections.Concurrent;

namespace MinimalApi.Extensions.Npgsql.MessageQueue;

/// <summary>
/// Shared one-time schema/table creation for the queue, event and subscription tables.
/// </summary>
internal static class MqSchema
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new();
    private static readonly ConcurrentDictionary<string, byte> Created = new();

    internal const string NotifyChannel = "mq_event";

    internal static async Task EnsureAsync(NpgsqlMessageQueueOptions options, NpgsqlConnection conn, CancellationToken token)
    {
        if (!options.AutoCreateTables) return;

        var key = options.ConnectionString + "|" + options.SchemaName;
        if (Created.ContainsKey(key)) return;

        var gate = Locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (Created.ContainsKey(key)) return;

            var s = $"\"{options.SchemaName}\"";
            await using var cmd = new NpgsqlCommand($"""
                CREATE SCHEMA IF NOT EXISTS {s};
                CREATE TABLE IF NOT EXISTS {s}.message (
                    id                bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    queue             text NOT NULL,
                    payload           bytea NOT NULL,
                    payload_type      text NOT NULL,
                    status            smallint NOT NULL DEFAULT 0,
                    visible_at        timestamptz NOT NULL DEFAULT now(),
                    attempts          int NOT NULL DEFAULT 0,
                    max_attempts      int NOT NULL,
                    visibility_seconds double precision NULL,
                    created_at        timestamptz NOT NULL DEFAULT now()
                );
                CREATE INDEX IF NOT EXISTS ix_message_ready ON {s}.message (queue, visible_at) WHERE status IN (0, 1);
                CREATE TABLE IF NOT EXISTS {s}.event (
                    id           bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    topic        text NOT NULL,
                    payload      bytea NOT NULL,
                    payload_type text NOT NULL,
                    created_at   timestamptz NOT NULL DEFAULT now()
                );
                CREATE INDEX IF NOT EXISTS ix_event_topic_id ON {s}.event (topic, id);
                CREATE TABLE IF NOT EXISTS {s}.subscription (
                    topic      text NOT NULL,
                    subscriber text NOT NULL,
                    last_id    bigint NOT NULL DEFAULT 0,
                    PRIMARY KEY (topic, subscriber)
                );
                """, conn);
            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);

            Created[key] = 0;
        }
        finally
        {
            gate.Release();
        }
    }
}
