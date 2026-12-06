using ERP.SharedKernel.Events;
using ERP.SharedKernel.Events.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ERP.SharedKernel.Tests.Events;

/// <summary>
/// Tests for the <see cref="EventBus"/> facade (TDS v2.0 §4.6, milestone
/// M12): domain events route to the in-process leg, integration events to
/// the outbox leg.
/// </summary>
public class EventBusTests
{
    private sealed class EventBusInvoiceIssuedEvent : IntegrationEvent
    {
        public string InvoiceNumber { get; init; } = string.Empty;
    }

    private sealed class TestDomainEvent : DomainEvent
    {
    }

    private sealed class RecordingEventPublisher : IEventPublisher
    {
        public List<DomainEvent> Published { get; } = new();

        public Task PublishAsync(DomainEvent domainEvent)
        {
            Published.Add(domainEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingIntegrationBus : IIntegrationEventBus
    {
        public List<IntegrationEvent> Published { get; } = new();

        public Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(integrationEvent);
            return Task.CompletedTask;
        }
    }

    private static (ServiceProvider Provider, RecordingEventPublisher Publisher, RecordingIntegrationBus Bus) Build()
    {
        var services = new ServiceCollection();
        var publisher = new RecordingEventPublisher();
        var bus = new RecordingIntegrationBus();
        services.AddSingleton<IEventPublisher>(publisher);
        services.AddSingleton<IIntegrationEventBus>(bus);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddErpLightOutbox();
        var provider = services.BuildServiceProvider();
        return (provider, publisher, bus);
    }

    [Fact]
    public async Task PublishAsync_DomainEvent_TakesInProcessLeg()
    {
        // Arrange
        var (provider, publisher, bus) = Build();
        var eventBus = provider.GetRequiredService<IEventBus>();
        var domainEvent = new TestDomainEvent();

        // Act
        await eventBus.PublishAsync(domainEvent);

        // Assert
        var delivered = Assert.Single(publisher.Published);
        Assert.Same(domainEvent, delivered);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task PublishAsync_IntegrationEvent_TakesOutboxLeg()
    {
        // Arrange
        var (provider, publisher, bus) = Build();
        var eventBus = provider.GetRequiredService<IEventBus>();
        var integrationEvent = new EventBusInvoiceIssuedEvent
        {
            InvoiceNumber = "INV-101",
            CorrelationId = "corr-m12",
            SourceModule = "finance"
        };

        // Act
        await eventBus.PublishAsync(integrationEvent);

        // Assert
        var delivered = Assert.Single(bus.Published);
        Assert.Same(integrationEvent, delivered);
        Assert.Empty(publisher.Published);
    }

    [Fact]
    public async Task AddErpLightOutbox_RegistersEventBusFacade()
    {
        // Arrange
        var (provider, _, _) = Build();

        // Act + Assert: the facade is registered and resolvable with both
        // legs wired from the container.
        var eventBus = provider.GetRequiredService<IEventBus>();
        Assert.IsType<EventBus>(eventBus);
        await eventBus.PublishAsync(new TestDomainEvent());
        await eventBus.PublishAsync(new EventBusInvoiceIssuedEvent());
    }
}
