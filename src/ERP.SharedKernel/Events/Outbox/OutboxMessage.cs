namespace ERP.SharedKernel.Events.Outbox;

/// <summary>
/// Delivery status of an outbox message (TDS v2.0 §4.6, milestone M8).
/// </summary>
public enum OutboxMessageStatus
{
    /// <summary>
    /// Waiting for the dispatcher (including scheduled retries).
    /// </summary>
    Pending = 0,

    /// <summary>
    /// Successfully delivered to all in-process handlers.
    /// </summary>
    Dispatched = 1,

    /// <summary>
    /// Permanently failed after exhausting retries; kept for inspection.
    /// </summary>
    Failed = 2
}

/// <summary>
/// A persisted integration event (one PostgreSQL outbox row, TDS v2.0 §4.6).
/// The publishing module enqueues the row; the background
/// <see cref="OutboxDispatcher"/> claims due rows and delivers them.
/// </summary>
public class OutboxMessage
{
    /// <summary>
    /// Gets or sets the row id (the event's <c>EventId</c>).
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Gets or sets the CLR type name of the integration event
    /// (resolved back to a type by <see cref="IIntegrationEventTypeResolver"/>).
    /// </summary>
    public string EventType { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the JSON payload of the integration event.
    /// </summary>
    public string Payload { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the correlation id of the event (tracing).
    /// </summary>
    public string? CorrelationId { get; set; }

    /// <summary>
    /// Gets or sets the id of the module that published the event.
    /// </summary>
    public string SourceModule { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets when the event occurred (UTC).
    /// </summary>
    public DateTime OccurredAt { get; set; }

    /// <summary>
    /// Gets or sets when the outbox row was created (UTC).
    /// </summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// Gets or sets the delivery status of the message.
    /// </summary>
    public OutboxMessageStatus Status { get; set; } = OutboxMessageStatus.Pending;

    /// <summary>
    /// Gets or sets how many delivery attempts have been made.
    /// </summary>
    public int AttemptCount { get; set; }

    /// <summary>
    /// Gets or sets when the last delivery attempt was made (UTC).
    /// </summary>
    public DateTime? LastAttemptAt { get; set; }

    /// <summary>
    /// Gets or sets when the next delivery attempt is due (UTC); messages
    /// with a future due time are skipped by the dispatcher's claim query.
    /// </summary>
    public DateTime? NextAttemptAt { get; set; }

    /// <summary>
    /// Gets or sets when the message was successfully dispatched (UTC).
    /// </summary>
    public DateTime? DispatchedAt { get; set; }

    /// <summary>
    /// Gets or sets the error of the last failed delivery attempt.
    /// </summary>
    public string? LastError { get; set; }
}
