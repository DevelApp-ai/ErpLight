using System.Text.Json;

namespace ERP.SharedKernel.Events.Outbox;

/// <summary>
/// Outbox-backed <see cref="IIntegrationEventBus"/> (TDS v2.0 §4.6,
/// milestone M8): <see cref="PublishAsync"/> persists the event as an
/// outbox row and returns; delivery happens asynchronously via the
/// background dispatcher. The JSON payload is serialized from the concrete
/// event type so subclass properties round-trip.
/// </summary>
public class OutboxEventBus : IIntegrationEventBus
{
    private readonly IOutboxStore _store;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutboxEventBus"/> class.
    /// </summary>
    /// <param name="store">The outbox store.</param>
    public OutboxEventBus(IOutboxStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    /// <inheritdoc />
    public Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var message = new OutboxMessage
        {
            Id = integrationEvent.EventId,
            EventType = integrationEvent.EventType,
            Payload = JsonSerializer.Serialize(
                integrationEvent, integrationEvent.GetType(), OutboxSerialization.Options),
            CorrelationId = integrationEvent.CorrelationId,
            SourceModule = integrationEvent.SourceModule ?? string.Empty,
            OccurredAt = integrationEvent.OccurredAt,
            CreatedAt = DateTime.UtcNow,
            Status = OutboxMessageStatus.Pending
        };

        return _store.EnqueueAsync(message, cancellationToken);
    }
}

/// <summary>
/// Shared JSON settings for outbox payloads (camelCase, case-insensitive);
/// the bus serializes and the dispatcher deserializes with the same
/// options, so payloads always round-trip.
/// </summary>
internal static class OutboxSerialization
{
    /// <summary>
    /// The serializer options used for outbox payloads.
    /// </summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
