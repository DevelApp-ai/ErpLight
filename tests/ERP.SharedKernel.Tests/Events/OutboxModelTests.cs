using ERP.SharedKernel.Events;
using ERP.SharedKernel.Events.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ERP.SharedKernel.Tests.Events;

/// <summary>
/// Tests for the outbox EF model mapping and DI registration (TDS v2.0
/// §4.6, milestone M8): the outbox owns schema "outbox" with table
/// "integration_events", the due-scan index exists, and
/// <see cref="OutboxServiceCollectionExtensions.AddErpLightOutbox"/>
/// registers a working bus -> store -> dispatcher pipeline.
/// </summary>
public class OutboxModelTests
{
    private sealed class OutboxModelTestEvent : IntegrationEvent
    {
        public string ShipmentNumber { get; init; } = string.Empty;
    }

    private static IModel BuildModel()
    {
        var options = new DbContextOptionsBuilder<OutboxDbContext>()
            .UseNpgsql("Host=localhost;Port=5432;Database=erplight")
            .Options;
        using var context = new OutboxDbContext(options);
        return context.Model;
    }

    [Fact]
    public void Model_MapsOutboxMessageToOutboxSchemaIntegrationEventsTable()
    {
        // Arrange
        var entityType = BuildModel().FindEntityType(typeof(OutboxMessage));

        // Assert
        Assert.NotNull(entityType);
        Assert.Equal("integration_events", entityType!.GetTableName());
        Assert.Equal("outbox", entityType.GetSchema());
        Assert.Equal(OutboxDbContext.SchemaName, entityType.GetSchema());
    }

    [Fact]
    public void Model_EnforcesRequiredAndMaxLength()
    {
        // Arrange
        var entityType = BuildModel().FindEntityType(typeof(OutboxMessage));
        Assert.NotNull(entityType);

        // Assert
        AssertString(entityType!, nameof(OutboxMessage.EventType), required: true, maxLength: 200);
        AssertString(entityType!, nameof(OutboxMessage.Payload), required: true, maxLength: null);
        AssertString(entityType!, nameof(OutboxMessage.SourceModule), required: true, maxLength: 100);
        AssertString(entityType!, nameof(OutboxMessage.CorrelationId), required: false, maxLength: 100);
        AssertString(entityType!, nameof(OutboxMessage.LastError), required: false, maxLength: 4000);
    }

    private static void AssertString(IEntityType entityType, string propertyName, bool required, int? maxLength)
    {
        var property = entityType.FindProperty(propertyName);
        Assert.NotNull(property);
        Assert.Equal(!required, property!.IsNullable);
        Assert.Equal(maxLength, property.GetMaxLength());
    }

    [Fact]
    public void Model_IndexesDueScanColumns()
    {
        // Arrange
        var entityType = BuildModel().FindEntityType(typeof(OutboxMessage));
        Assert.NotNull(entityType);

        // Assert: the dispatcher's claim query filters on status and due
        // time, so the composite index must exist in that column order.
        Assert.Contains(entityType!.GetIndexes(), index =>
            index.Properties.Select(p => p.Name).SequenceEqual(
                new[] { nameof(OutboxMessage.Status), nameof(OutboxMessage.NextAttemptAt) }));
    }

    [Fact]
    public void AddErpLightOutbox_RegistersBusStoreResolverDispatcherAndOptions()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddDbContext<OutboxDbContext>(options =>
            options.UseInMemoryDatabase("outbox-registration"));
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddErpLightOutbox(options => options.AutoDispatch = false);

        using var provider = services.BuildServiceProvider();

        // Act + Assert
        Assert.NotNull(provider.GetRequiredService<IIntegrationEventBus>());
        Assert.NotNull(provider.GetRequiredService<IOutboxStore>());
        Assert.NotNull(provider.GetRequiredService<IIntegrationEventTypeResolver>());
        Assert.NotNull(provider.GetRequiredService<OutboxDispatcher>());
        Assert.False(provider.GetRequiredService<IOptions<OutboxOptions>>().Value.AutoDispatch);
    }

    [Fact]
    public async Task BusThroughEfOutboxStore_RoundTripsEndToEnd()
    {
        // Arrange: the full M8 leg - publish persists in the outbox store,
        // the claim returns the pending message, dispatching clears it.
        var services = new ServiceCollection();
        services.AddDbContext<OutboxDbContext>(options =>
            options.UseInMemoryDatabase("outbox-e2e"));
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddErpLightOutbox();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IIntegrationEventBus>();
        var store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();
        var integrationEvent = new OutboxModelTestEvent
        {
            ShipmentNumber = "SHIP-100",
            CorrelationId = "corr-e2e",
            SourceModule = "inventory"
        };

        // Act
        await bus.PublishAsync(integrationEvent);
        var claimed = await store.ClaimDueAsync(10);

        // Assert: the event is persisted and due exactly once.
        var message = Assert.Single(claimed);
        Assert.Equal(integrationEvent.EventId, message.Id);
        Assert.Equal(OutboxMessageStatus.Pending, message.Status);
        Assert.Equal(1, await store.CountPendingAsync());

        // Act: dispatch outcome.
        await store.MarkDispatchedAsync(message);

        // Assert: nothing pending, nothing due.
        Assert.Equal(0, await store.CountPendingAsync());
        Assert.Empty(await store.ClaimDueAsync(10));
    }
}
