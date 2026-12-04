namespace ERP.SharedKernel.Events;

/// <summary>
/// Base class for integration events (TDS v2.0 §4.6, milestone M8).
/// Unlike in-process <see cref="DomainEvent"/>s, integration events cross
/// plugin boundaries: they are persisted in the PostgreSQL outbox and
/// delivered asynchronously by the background outbox dispatcher to
/// in-process handlers and (from milestone M12) external adapters. Every
/// event carries a correlation id for cross-cutting tracing.
/// </summary>
public abstract class IntegrationEvent
{
    /// <summary>
    /// Gets the unique identifier for this event instance.
    /// </summary>
    public Guid EventId { get; init; } = Guid.NewGuid();

    /// <summary>
    /// Gets the timestamp (UTC) when this event was created.
    /// </summary>
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;

    /// <summary>
    /// Gets the name/type of this event.
    /// </summary>
    public string EventType => GetType().Name;

    /// <summary>
    /// Gets the correlation id for cross-cutting tracing (the host
    /// correlation middleware assigns one per request).
    /// </summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    /// Gets the id of the module that published this event.
    /// </summary>
    public string? SourceModule { get; init; }
}

/// <summary>
/// Publishes integration events through the outbox (TDS v2.0 §4.6).
/// The default implementation persists the event in the outbox table and
/// returns; delivery happens asynchronously via the outbox dispatcher.
/// </summary>
public interface IIntegrationEventBus
{
    /// <summary>
    /// Publishes an integration event by persisting it in the outbox.
    /// </summary>
    /// <param name="integrationEvent">The event to publish.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task representing the publish operation.</returns>
    Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default);
}

/// <summary>
/// Handles a delivered integration event. Plugins implement this interface
/// to react to events published by other plugins; the outbox dispatcher
/// resolves every registered handler for the event's type.
/// </summary>
/// <typeparam name="TEvent">The type of event to handle.</typeparam>
public interface IIntegrationEventHandler<in TEvent> where TEvent : IntegrationEvent
{
    /// <summary>
    /// Handles the delivered integration event.
    /// </summary>
    /// <param name="integrationEvent">The delivered event.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task representing the handling operation.</returns>
    Task HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken = default);
}
