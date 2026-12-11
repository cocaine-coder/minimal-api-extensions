namespace MinimalApi.Extensions.Npgsql.MessageQueue;

/// <summary>
/// A message received from an <see cref="IWorkQueue"/>, hidden from other consumers until
/// the visibility timeout expires. Call <see cref="IWorkQueue.CompleteAsync"/> when done.
/// </summary>
/// <param name="Id">Row id; pass to <c>CompleteAsync</c> on success.</param>
/// <param name="Message">The deserialized payload.</param>
/// <param name="Attempts">Delivery attempt count, including this one.</param>
public readonly record struct WorkItem<T>(long Id, T Message, int Attempts);

/// <summary>
/// Competing-consumer queue: each message is processed by exactly one worker per attempt.
/// Delivery is at-least-once — handlers must be idempotent.
/// </summary>
public interface IWorkQueue
{
    /// <summary>
    /// Enqueues a message. Returns the row id.
    /// </summary>
    /// <param name="queue">Logical queue name (any string).</param>
    /// <param name="message">Payload; serialized by <see cref="IMessageSerializer"/>.</param>
    /// <param name="visibilityTimeout">Per-message override of <see cref="NpgsqlMessageQueueOptions.DefaultVisibilityTimeout"/>.</param>
    /// <param name="maxAttempts">Per-message override of <see cref="NpgsqlMessageQueueOptions.DefaultMaxAttempts"/>.</param>
    /// <param name="delay">Hide the message until this much time has passed (delayed/scheduled delivery).</param>
    Task<long> EnqueueAsync<T>(
        string queue,
        T message,
        TimeSpan? visibilityTimeout = null,
        int? maxAttempts = null,
        TimeSpan? delay = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically claims up to <paramref name="maxCount"/> ready messages for this consumer.
    /// Other consumers cannot see them until they are completed or the visibility timeout expires.
    /// Messages that exhaust their attempt budget become dead letters and are never returned again.
    /// </summary>
    Task<IReadOnlyList<WorkItem<T>>> ReceiveAsync<T>(string queue, int maxCount = 1, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a successfully processed message.
    /// </summary>
    Task CompleteAsync(long id, CancellationToken cancellationToken = default);
}
