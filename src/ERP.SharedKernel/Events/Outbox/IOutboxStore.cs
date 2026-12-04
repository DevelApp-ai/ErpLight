namespace ERP.SharedKernel.Events.Outbox;

/// <summary>
/// Persistence contract for the outbox (TDS v2.0 §4.6, milestone M8). The
/// default EF Core implementation writes to <see cref="OutboxDbContext"/>;
/// tests use fakes.
/// </summary>
public interface IOutboxStore
{
    /// <summary>
    /// Persists a new outbox message. The insert is atomic: once this
    /// returns, the event cannot be lost.
    /// </summary>
    /// <param name="message">The message to enqueue.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task representing the enqueue operation.</returns>
    Task EnqueueAsync(OutboxMessage message, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns up to <paramref name="maxBatchSize"/> due messages
    /// (pending, not parked as failed, whose retry time has passed),
    /// oldest first.
    /// </summary>
    /// <param name="maxBatchSize">The maximum number of messages to claim.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The claimed messages.</returns>
    Task<IReadOnlyList<OutboxMessage>> ClaimDueAsync(int maxBatchSize, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks a message as successfully dispatched.
    /// </summary>
    /// <param name="message">The dispatched message.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task representing the update operation.</returns>
    Task MarkDispatchedAsync(OutboxMessage message, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a failed delivery attempt. A non-null
    /// <paramref name="nextAttemptAt"/> schedules a retry; a null value
    /// parks the message as <see cref="OutboxMessageStatus.Failed"/>
    /// (dead letter).
    /// </summary>
    /// <param name="message">The failed message.</param>
    /// <param name="error">The error of the failed attempt.</param>
    /// <param name="nextAttemptAt">The retry due time, or null to park.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task representing the update operation.</returns>
    Task MarkFailedAsync(OutboxMessage message, string error, DateTime? nextAttemptAt, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the messages currently waiting for delivery (including
    /// scheduled retries).
    /// </summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number of pending messages.</returns>
    Task<int> CountPendingAsync(CancellationToken cancellationToken = default);
}
