using ERP.SharedKernel.Events;
using ERP.SharedKernel.Events.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ERP.SharedKernel.Tests.Events;

/// <summary>
/// Tests for <see cref="OutboxDispatcher"/> (TDS v2.0 §4.6, milestone M8):
/// delivery of due outbox messages to registered integration handlers,
/// retry with backoff on handler failures, terminal dead-letter parking
/// after <see cref="OutboxOptions.MaxAttempts"/>, and delivery without
/// any registered handler.
/// </summary>
public class OutboxDispatcherTests
{
    private sealed class InvoiceIssuedTestEvent : IntegrationEvent
    {
        public string InvoiceNumber { get; init; } = string.Empty;
    }

    private sealed class RecordingHandler : IIntegrationEventHandler<InvoiceIssuedTestEvent>
    {
        public List<InvoiceIssuedTestEvent> Handled { get; } = new();

        public bool Throw { get; set; }

        public Task HandleAsync(InvoiceIssuedTestEvent integrationEvent, CancellationToken cancellationToken = default)
        {
            if (Throw)
            {
                throw new InvalidOperationException("handler exploded");
            }

            Handled.Add(integrationEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class ScriptedOutboxStore : IOutboxStore
    {
        private readonly List<OutboxMessage> _batch = new();

        public List<OutboxMessage> Enqueued { get; } = new();

        public List<Guid> Dispatched { get; } = new();

        public List<(OutboxMessage Message, string Error, DateTime? NextAttemptAt)> Failed { get; } = new();

        public void ScriptNextBatch(params OutboxMessage[] messages)
        {
            _batch.Clear();
            _batch.AddRange(messages);
        }

        public Task EnqueueAsync(OutboxMessage message, CancellationToken cancellationToken = default)
        {
            Enqueued.Add(message);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<OutboxMessage>> ClaimDueAsync(int maxBatchSize, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OutboxMessage>>(_batch.Take(maxBatchSize).ToList());

        public Task MarkDispatchedAsync(OutboxMessage message, CancellationToken cancellationToken = default)
        {
            Dispatched.Add(message.Id);
            return Task.CompletedTask;
        }

        public Task MarkFailedAsync(OutboxMessage message, string error, DateTime? nextAttemptAt, CancellationToken cancellationToken = default)
        {
            Failed.Add((message, error, nextAttemptAt));
            return Task.CompletedTask;
        }

        public Task<int> CountPendingAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(0);
    }

    private static (ServiceProvider Provider, RecordingHandler Handler, ScriptedOutboxStore Store) BuildHost(
        bool registerHandler = true,
        Action<OutboxOptions>? configure = null)
    {
        var services = new ServiceCollection();
        var store = new ScriptedOutboxStore();
        var handler = new RecordingHandler();

        // The fake store is registered BEFORE AddErpLightOutbox so its
        // TryAdd registrations do not override it.
        services.AddSingleton<IOutboxStore>(store);
        if (registerHandler)
        {
            services.AddSingleton<IIntegrationEventHandler<InvoiceIssuedTestEvent>>(handler);
        }
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddErpLightOutbox(configure);

        var provider = services.BuildServiceProvider();
        return (provider, handler, store);
    }

    [Fact]
    public async Task Dispatch_DeliversEventToHandlerAndMarksDispatched()
    {
        // Arrange: publish through the bus to get a realistic outbox row.
        var (provider, handler, store) = BuildHost();
        var bus = provider.GetRequiredService<IIntegrationEventBus>();
        var integrationEvent = new InvoiceIssuedTestEvent
        {
            InvoiceNumber = "INV-001",
            CorrelationId = "corr-m8",
            SourceModule = "finance"
        };
        await bus.PublishAsync(integrationEvent);
        store.ScriptNextBatch(store.Enqueued.ToArray());

        var dispatcher = provider.GetRequiredService<OutboxDispatcher>();

        // Act
        var dispatched = await dispatcher.DispatchDueOnceAsync();

        // Assert
        Assert.Equal(1, dispatched);
        var delivered = Assert.Single(handler.Handled);
        Assert.Equal("INV-001", delivered.InvoiceNumber);
        Assert.Equal(integrationEvent.EventId, delivered.EventId);
        Assert.Equal("corr-m8", delivered.CorrelationId);
        Assert.Equal(store.Enqueued[0].Id, Assert.Single(store.Dispatched));
        Assert.Empty(store.Failed);
    }

    [Fact]
    public async Task Dispatch_HandlerThrows_MarksFailedWithRetry()
    {
        // Arrange
        var (provider, handler, store) = BuildHost();
        handler.Throw = true;
        var bus = provider.GetRequiredService<IIntegrationEventBus>();
        await bus.PublishAsync(new InvoiceIssuedTestEvent { InvoiceNumber = "INV-002" });
        store.ScriptNextBatch(store.Enqueued.ToArray());
        var dispatcher = provider.GetRequiredService<OutboxDispatcher>();

        // Act
        var dispatched = await dispatcher.DispatchDueOnceAsync();

        // Assert
        Assert.Equal(1, dispatched);
        Assert.Empty(store.Dispatched);
        Assert.Empty(handler.Handled);
        var failure = Assert.Single(store.Failed);
        Assert.Contains("handler exploded", failure.Error);
        Assert.NotNull(failure.NextAttemptAt);
    }

    [Fact]
    public async Task Dispatch_ExhaustedAttempts_MarksFailedTerminally()
    {
        // Arrange: one attempt away from the limit.
        var (provider, handler, store) = BuildHost(configure: options => options.MaxAttempts = 3);
        handler.Throw = true;
        var bus = provider.GetRequiredService<IIntegrationEventBus>();
        await bus.PublishAsync(new InvoiceIssuedTestEvent { InvoiceNumber = "INV-003" });
        store.Enqueued[0].AttemptCount = 2;
        store.ScriptNextBatch(store.Enqueued.ToArray());
        var dispatcher = provider.GetRequiredService<OutboxDispatcher>();

        // Act
        await dispatcher.DispatchDueOnceAsync();

        // Assert: no next attempt is scheduled, the message is dead.
        var failure = Assert.Single(store.Failed);
        Assert.Null(failure.NextAttemptAt);
    }

    [Fact]
    public async Task Dispatch_UnknownEventType_MarksFailedWithRetry()
    {
        // Arrange: a payload for an event type that is not loaded (e.g.
        // published by a plugin that is not installed).
        var (provider, _, store) = BuildHost();
        store.ScriptNextBatch(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventType = "NoSuchIntegrationEvent",
            Payload = "{}",
            SourceModule = "ghost",
            OccurredAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            Status = OutboxMessageStatus.Pending
        });
        var dispatcher = provider.GetRequiredService<OutboxDispatcher>();

        // Act
        var dispatched = await dispatcher.DispatchDueOnceAsync();

        // Assert
        Assert.Equal(1, dispatched);
        var failure = Assert.Single(store.Failed);
        Assert.Contains("No loaded integration event type", failure.Error);
        Assert.NotNull(failure.NextAttemptAt);
    }

    [Fact]
    public async Task Dispatch_NoHandlersRegistered_MarksDispatched()
    {
        // Arrange
        var (provider, handler, store) = BuildHost(registerHandler: false);
        var bus = provider.GetRequiredService<IIntegrationEventBus>();
        await bus.PublishAsync(new InvoiceIssuedTestEvent { InvoiceNumber = "INV-004" });
        store.ScriptNextBatch(store.Enqueued.ToArray());
        var dispatcher = provider.GetRequiredService<OutboxDispatcher>();

        // Act
        var dispatched = await dispatcher.DispatchDueOnceAsync();

        // Assert: an event with no handlers is delivered, not an error.
        Assert.Equal(1, dispatched);
        Assert.Empty(handler.Handled);
        Assert.Single(store.Dispatched);
        Assert.Empty(store.Failed);
    }
}
