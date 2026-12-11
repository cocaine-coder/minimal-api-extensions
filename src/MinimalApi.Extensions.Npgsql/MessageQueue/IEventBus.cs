namespace MinimalApi.Extensions.Npgsql.MessageQueue;

/// <summary>
/// Durable publish/subscribe: every event is stored once and delivered to <b>all</b> subscribers,
/// each tracking its own cursor. Delivery is at-least-once — handlers must be idempotent.
/// </summary>
public interface IEventBus
{
    /// <summary>
    /// Stores the event and wakes subscribers via LISTEN/NOTIFY (in one round trip).
    /// </summary>
    Task PublishAsync<T>(string topic, T @event, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs a consume loop for one (topic, subscriber) pair until <paramref name="stoppingToken"/> is cancelled.
    /// New subscribers start at the current end of the log (no replay of older events);
    /// set the cursor manually to replay. Host this in a <c>BackgroundService</c>.
    /// Handler exceptions are logged and retried without advancing the cursor;
    /// events that fail to deserialize are skipped so one poison event cannot block the topic.
    /// </summary>
    Task SubscribeAsync<T>(
        string topic,
        string subscriber,
        Func<T, CancellationToken, Task> handler,
        CancellationToken stoppingToken);
}
