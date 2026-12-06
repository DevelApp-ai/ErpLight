using ERP.SharedKernel.Events;
using ERP.SharedKernel.Events.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ERP.SharedKernel.Tests.Events;

/// <summary>
/// Tests for the outbox dispatcher's external-adapter leg (TDS v2.0 §4.6,
/// milestone M12): dispatched integration events are handed to every
/// registered <see cref="IOutboxExternalPublisher"/> after the in-process
/// handlers; a throwing publisher fails the delivery so the outbox retry
/// with backoff takes over.
/// </summary>
public class OutboxExternalPublisherTests
{
    private sealed class ExternalPublisherInvoiceIssuedEvent : IntegrationEvent
    {
        public string InvoiceNumber { get; init; } = string.Empty;
    }

    private sealed class RecordingHandler : IIntegrationEventHandler<ExternalPublisherInvoiceIssuedEvent>
    {
        public List<ExternalPublisherInvoiceIssuedEvent> Handled { get; } = new();

        public Task HandleAsync(ExternalPublisherInvoiceIssuedEvent integrationEvent, CancellationToken cancellationToken = default)
        {
            Handled.Add(integrationEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingExternalPublisher : IOutboxExternalPublisher
    {
        public List<IntegrationEvent> Published { get; } = new();

        public Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(integrationEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingExternalPublisher : IOutboxExternalPublisher
    {
        public Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("postmaster unreachable");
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

    private static async Task<(ServiceProvider Provider, ScriptedOutboxStore Store)> PublishAndDispatchAsync(
        Action<ServiceCollection>? registerExternal = null,
        bool registerHandler = true)
    {
        var services = new ServiceCollection();
        var store = new ScriptedOutboxStore();
        services.AddSingleton<IOutboxStore>(store);
        if (registerHandler)
        {
            services.AddSingleton<IIntegrationEventHandler<ExternalPublisherInvoiceIssuedEvent>>(new RecordingHandler());
        }

        registerExternal?.Invoke(services);

        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddErpLightOutbox();

        var provider = services.BuildServiceProvider();
        var bus = provider.GetRequiredService<IIntegrationEventBus>();
        await bus.PublishAsync(new ExternalPublisherInvoiceIssuedEvent
        {
            InvoiceNumber = "INV-M12",
            CorrelationId = "corr-m12",
            SourceModule = "finance"
        });
        store.ScriptNextBatch(store.Enqueued.ToArray());
        await provider.GetRequiredService<OutboxDispatcher>().DispatchDueOnceAsync();
        return (provider, store);
    }

    [Fact]
    public async Task Dispatch_PublishesToExternalPublisherAfterHandlers()
    {
        // Arrange
        var publisher = new RecordingExternalPublisher();
        var (provider, store) = await PublishAndDispatchAsync(
            services => services.AddSingleton<IOutboxExternalPublisher>(publisher));

        // Assert: the external publisher received the deserialized event
        // with the same identity as the outbox row.
        var published = Assert.Single(publisher.Published);
        Assert.Equal("INV-M12", ((ExternalPublisherInvoiceIssuedEvent)published).InvoiceNumber);
        Assert.Equal("corr-m12", published.CorrelationId);
        Assert.Equal(store.Enqueued[0].Id, published.EventId);
        Assert.Equal(store.Enqueued[0].Id, Assert.Single(store.Dispatched));
        Assert.Empty(store.Failed);
    }

    [Fact]
    public async Task Dispatch_InvokesEveryRegisteredExternalPublisher()
    {
        // Arrange
        var first = new RecordingExternalPublisher();
        var second = new RecordingExternalPublisher();
        await PublishAndDispatchAsync(services =>
        {
            services.AddSingleton<IOutboxExternalPublisher>(first);
            services.AddSingleton<IOutboxExternalPublisher>(second);
        });

        // Assert
        Assert.Single(first.Published);
        Assert.Single(second.Published);
    }

    [Fact]
    public async Task Dispatch_ExternalPublisherThrows_MarksFailedWithRetry()
    {
        // Arrange
        var (_, store) = await PublishAndDispatchAsync(
            services => services.AddSingleton<IOutboxExternalPublisher>(new ThrowingExternalPublisher()));

        // Assert: the delivery failed, a retry is scheduled and the
        // message is NOT marked dispatched.
        Assert.Empty(store.Dispatched);
        var failure = Assert.Single(store.Failed);
        Assert.Contains("postmaster unreachable", failure.Error);
        Assert.NotNull(failure.NextAttemptAt);
    }

    [Fact]
    public async Task Dispatch_NoExternalPublisherRegistered_StillDispatches()
    {
        // Arrange: pre-M12 composition (no adapters).
        var (_, store) = await PublishAndDispatchAsync();

        // Assert
        Assert.Equal(store.Enqueued[0].Id, Assert.Single(store.Dispatched));
        Assert.Empty(store.Failed);
    }
}
