namespace ERP.SharedKernel.Events;

/// <summary>
/// Unified publish facade over the event bus legs (TDS v2.0 §4.6,
/// milestone M12). Domain events take the in-process leg
/// (<see cref="IEventPublisher"/>); integration events take the outbox leg
/// (<see cref="IIntegrationEventBus"/>: persisted in the outbox, then
/// delivered by the background dispatcher to in-process handlers and to
/// every registered <see cref="IOutboxExternalPublisher"/> adapter, the
/// Postmaster transport being the first). The facade exists so plugins
/// have one dependency for publishing; correlation ids flow through the
/// underlying legs unchanged.
/// </summary>
public interface IEventBus
{
    /// <summary>
    /// Publishes a domain event through the in-process leg.
    /// </summary>
    /// <param name="domainEvent">The domain event.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task representing the publish operation.</returns>
    Task PublishAsync(DomainEvent domainEvent, CancellationToken cancellationToken = default);

    /// <summary>
    /// Publishes an integration event through the outbox leg.
    /// </summary>
    /// <param name="integrationEvent">The integration event.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task representing the publish operation.</returns>
    Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default <see cref="IEventBus"/> implementation delegating to the
/// registered <see cref="IEventPublisher"/> and
/// <see cref="IIntegrationEventBus"/>.
/// </summary>
public class EventBus : IEventBus
{
    private readonly IEventPublisher _eventPublisher;
    private readonly IIntegrationEventBus _integrationEventBus;

    /// <summary>
    /// Initializes a new instance of the <see cref="EventBus"/> class.
    /// </summary>
    /// <param name="eventPublisher">The in-process publisher (leg 1).</param>
    /// <param name="integrationEventBus">The outbox-backed bus (leg 2/3).</param>
    public EventBus(IEventPublisher eventPublisher, IIntegrationEventBus integrationEventBus)
    {
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _integrationEventBus = integrationEventBus ?? throw new ArgumentNullException(nameof(integrationEventBus));
    }

    /// <inheritdoc />
    public Task PublishAsync(DomainEvent domainEvent, CancellationToken cancellationToken = default)
    {
        // IEventPublisher (pre-M12 contract) has no cancellation parameter;
        // the token is accepted for facade symmetry and currently unused.
        return _eventPublisher.PublishAsync(domainEvent);
    }

    /// <inheritdoc />
    public Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
        => _integrationEventBus.PublishAsync(integrationEvent, cancellationToken);
}
