namespace ERP.SharedKernel.Events;

/// <summary>
/// External delivery adapter for outbox messages (TDS v2.0 §4.6,
/// milestone M12). The <see cref="Outbox.OutboxDispatcher"/> invokes every
/// registered publisher after the in-process handlers have run and before
/// the outbox message is marked dispatched. The Postmaster transport (the
/// host's <c>PostmasterTransport</c>) is the first implementation; it
/// routes integration events to Postmaster service/group messages for
/// cross-system integration.
/// <para>
/// Delivery is at-least-once: when a publisher throws, the dispatcher marks
/// the whole delivery attempt failed and retries with exponential backoff,
/// which re-invokes the in-process handlers as well. Adapters must be
/// idempotent.
/// </para>
/// </summary>
public interface IOutboxExternalPublisher
{
    /// <summary>
    /// Delivers the integration event to the external system.
    /// </summary>
    /// <param name="integrationEvent">The deserialized integration event.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task representing the publish operation.</returns>
    Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default);
}
