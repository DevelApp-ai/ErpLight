using System.Text.Json;
using ERP.SharedKernel.Events;
using ERP.SharedKernel.Events.Outbox;

namespace ERP.SharedKernel.Tests.Events;

/// <summary>
/// Tests for <see cref="OutboxEventBus"/> (TDS v2.0 §4.6, milestone M8):
/// publishing an integration event must persist it as a pending outbox
/// message whose JSON payload round-trips through the dispatcher.
/// </summary>
public class OutboxEventBusTests
{
    private sealed class OrderShippedTestEvent : IntegrationEvent
    {
        public string ShipmentNumber { get; init; } = string.Empty;
    }

    private sealed class RecordingOutboxStore : IOutboxStore
    {
        public List<OutboxMessage> Enqueued { get; } = new();

        public Task EnqueueAsync(OutboxMessage message, CancellationToken cancellationToken = default)
        {
            Enqueued.Add(message);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<OutboxMessage>> ClaimDueAsync(int maxBatchSize, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OutboxMessage>>(Array.Empty<OutboxMessage>());

        public Task MarkDispatchedAsync(OutboxMessage message, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task MarkFailedAsync(OutboxMessage message, string error, DateTime? nextAttemptAt, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task<int> CountPendingAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(0);
    }

    [Fact]
    public async Task Publish_PersistsEventAsPendingOutboxMessage()
    {
        // Arrange
        var store = new RecordingOutboxStore();
        var bus = new OutboxEventBus(store);
        var integrationEvent = new OrderShippedTestEvent
        {
            ShipmentNumber = "SHIP-001",
            CorrelationId = "corr-42",
            SourceModule = "orders"
        };

        // Act
        await bus.PublishAsync(integrationEvent);

        // Assert
        var message = Assert.Single(store.Enqueued);
        Assert.Equal(integrationEvent.EventId, message.Id);
        Assert.Equal("OrderShippedTestEvent", message.EventType);
        Assert.Equal("corr-42", message.CorrelationId);
        Assert.Equal("orders", message.SourceModule);
        Assert.Equal(integrationEvent.OccurredAt, message.OccurredAt);
        Assert.Equal(OutboxMessageStatus.Pending, message.Status);
    }

    [Fact]
    public async Task Publish_SerializesPayloadThatRoundTrips()
    {
        // Arrange
        var store = new RecordingOutboxStore();
        var bus = new OutboxEventBus(store);
        var integrationEvent = new OrderShippedTestEvent
        {
            ShipmentNumber = "SHIP-002",
            CorrelationId = "corr-43",
            SourceModule = "inventory"
        };

        // Act
        await bus.PublishAsync(integrationEvent);

        // Assert: the payload is JSON with camelCase properties (Web
        // defaults), which is what the dispatcher deserializes back.
        var payload = Assert.Single(store.Enqueued).Payload;
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        Assert.Equal("SHIP-002", root.GetProperty("shipmentNumber").GetString());
        Assert.Equal("corr-43", root.GetProperty("correlationId").GetString());
        Assert.Equal("inventory", root.GetProperty("sourceModule").GetString());
        Assert.Equal(integrationEvent.EventId, root.GetProperty("eventId").GetGuid());
    }

    [Fact]
    public async Task Publish_NullEvent_ThrowsArgumentNullException()
    {
        // Arrange
        var bus = new OutboxEventBus(new RecordingOutboxStore());

        // Act + Assert
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => bus.PublishAsync(null!));
    }

    [Fact]
    public void Ctor_NullStore_ThrowsArgumentNullException()
    {
        // Act + Assert
        Assert.Throws<ArgumentNullException>(() => new OutboxEventBus(null!));
    }
}
