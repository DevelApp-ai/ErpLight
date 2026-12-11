using System.Text.Json.Nodes;
using ERP.Host.Data;
using ERP.Host.Services.SchemaRegistry;
using ERP.SchemaRegistry;
using ERP.SharedKernel.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for the host schema registry service (TDS v3.0 sections 4.3
/// and 4.4, milestone M15): registration and single-active retirement,
/// tenant activation pinning and governance refusal, effective-schema
/// composition and caching, outbox publication, and write-path validation
/// with format assertion.
/// </summary>
public class SchemaRegistryServiceTests
{
    private const string Module = "Products";
    private const string Entity = "Product";

    private static JsonObject CoreSchema(int nameMaxLength = 20) => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["name"] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = nameMaxLength,
            },
            ["email"] = new JsonObject
            {
                ["type"] = "string",
                ["format"] = "email",
            },
        },
        ["required"] = new JsonArray("name"),
    };

    private static JsonObject NameOverlay(int nameMaxLength) => new()
    {
        ["properties"] = new JsonObject
        {
            ["name"] = new JsonObject
            {
                ["maxLength"] = nameMaxLength,
            },
        },
    };

    private static JsonObject ProductDocument(string name = "bolts", string email = "ops@example.com") => new()
    {
        ["name"] = name,
        ["email"] = email,
    };

    private sealed class Harness
    {
        public DbContextOptions<SchemaRegistryDbContext> Options { get; }

        public SchemaRegistryDbContext Database { get; }

        public Mock<IIntegrationEventBus> EventBus { get; }

        public List<IntegrationEvent> Published { get; }

        public EffectiveSchemaCache Cache { get; }

        public SchemaRegistryService Service { get; }

        public Harness()
        {
            Options = new DbContextOptionsBuilder<SchemaRegistryDbContext>()
                .UseInMemoryDatabase("schema-registry-" + Guid.NewGuid().ToString("N"))
                .Options;
            Database = new SchemaRegistryDbContext(Options);
            EventBus = new Mock<IIntegrationEventBus>();
            Published = new List<IntegrationEvent>();
            EventBus
                .Setup(bus => bus.PublishAsync(It.IsAny<IntegrationEvent>(), It.IsAny<CancellationToken>()))
                .Callback<IntegrationEvent, CancellationToken>((integrationEvent, _) => Published.Add(integrationEvent))
                .Returns(Task.CompletedTask);
            Cache = new EffectiveSchemaCache();
            Service = new SchemaRegistryService(
                Database, EventBus.Object, Cache, NullLogger<SchemaRegistryService>.Instance);
        }

        public Task<SchemaRegistryEntry> RegisterCoreAsync(
            string version = "1.0.0", int nameMaxLength = 20, SchemaEntryStatus status = SchemaEntryStatus.Active)
            => Service.RegisterAsync(Module, Entity, SchemaLayer.Core, version, CoreSchema(nameMaxLength), status);

        public Task RegisterOverlayAsync(
            SchemaLayer layer, string version, int nameMaxLength, SchemaEntryStatus status = SchemaEntryStatus.Active)
            => Service.RegisterAsync(Module, Entity, layer, version, NameOverlay(nameMaxLength), status);

        public Task<SchemaActivation> ActivateAsync(
            Guid tenantId, string? industryVersion = null, string? companyVersion = null)
            => Service.ActivateAsync(tenantId, Module, Entity, industryVersion, companyVersion);
    }

    [Fact]
    public async Task RegisterAsync_StoresEntryChecksumAndPublishesEvent()
    {
        // Arrange
        var harness = new Harness();

        // Act
        await harness.RegisterCoreAsync(status: SchemaEntryStatus.Draft);

        // Assert
        var stored = await harness.Service.GetEntryAsync(Module, Entity, SchemaLayer.Core, "1.0.0");
        Assert.NotNull(stored);
        Assert.Equal(SchemaEntryStatus.Draft, stored.Status);
        Assert.Equal(64, stored.Checksum.Length);
        Assert.Contains("name", stored.SchemaJson);
        var schemaUpdated = Assert.IsType<SchemaUpdatedEvent>(Assert.Single(harness.Published));
        Assert.Equal(Module, schemaUpdated.Module);
        Assert.Equal(Entity, schemaUpdated.Entity);
        Assert.Null(schemaUpdated.TenantId);
    }

    [Fact]
    public async Task RegisterAsync_MalformedVersion_ThrowsFormatException()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        await Assert.ThrowsAsync<FormatException>(
            () => harness.Service.RegisterAsync(Module, Entity, SchemaLayer.Core, "1.2", CoreSchema()));
        Assert.Empty(harness.Published);
    }

    [Fact]
    public async Task RegisterAsync_DuplicateVersion_ThrowsInvalidOperationException()
    {
        // Arrange
        var harness = new Harness();
        await harness.RegisterCoreAsync();

        // Act + Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.RegisterCoreAsync());
        Assert.Single(harness.Published);
    }

    [Fact]
    public async Task RegisterAsync_ActiveVersion_RetiresPreviousActiveVersion()
    {
        // Arrange
        var harness = new Harness();
        await harness.RegisterCoreAsync(version: "1.0.0");

        // Act
        await harness.RegisterCoreAsync(version: "2.0.0");

        // Assert
        var first = await harness.Service.GetEntryAsync(Module, Entity, SchemaLayer.Core, "1.0.0");
        var second = await harness.Service.GetEntryAsync(Module, Entity, SchemaLayer.Core, "2.0.0");
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(SchemaEntryStatus.Deprecated, first.Status);
        Assert.Equal(SchemaEntryStatus.Active, second.Status);
    }

    [Fact]
    public async Task SetStatusAsync_ActivatingVersion_RetiresPreviousActiveVersion()
    {
        // Arrange
        var harness = new Harness();
        await harness.RegisterCoreAsync(version: "1.0.0", status: SchemaEntryStatus.Draft);
        await harness.RegisterCoreAsync(version: "2.0.0", status: SchemaEntryStatus.Draft);
        await harness.Service.SetStatusAsync(Module, Entity, SchemaLayer.Core, "1.0.0", SchemaEntryStatus.Active);

        // Act
        await harness.Service.SetStatusAsync(Module, Entity, SchemaLayer.Core, "2.0.0", SchemaEntryStatus.Active);

        // Assert
        var first = await harness.Service.GetEntryAsync(Module, Entity, SchemaLayer.Core, "1.0.0");
        var second = await harness.Service.GetEntryAsync(Module, Entity, SchemaLayer.Core, "2.0.0");
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(SchemaEntryStatus.Deprecated, first.Status);
        Assert.Equal(SchemaEntryStatus.Active, second.Status);
    }

    [Fact]
    public async Task SetStatusAsync_UnknownVersion_ThrowsInvalidOperationException()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Service.SetStatusAsync(
                Module, Entity, SchemaLayer.Core, "9.9.9", SchemaEntryStatus.Active));
        Assert.Empty(harness.Published);
    }

    [Fact]
    public async Task ActivateAsync_PinsOverlayVersionsAndPublishesTenantEvent()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var harness = new Harness();
        await harness.RegisterCoreAsync();
        await harness.RegisterOverlayAsync(SchemaLayer.Industry, "1.0.0-industry", 10);
        await harness.RegisterOverlayAsync(SchemaLayer.Company, "2.0.0-company", 5);

        // Act
        var activation = await harness.ActivateAsync(tenantId, "1.0.0-industry", "2.0.0-company");

        // Assert
        Assert.Equal(tenantId, activation.TenantId);
        Assert.Equal("1.0.0-industry", activation.IndustryOverlayVersion);
        Assert.Equal("2.0.0-company", activation.CompanyOverlayVersion);
        var schemaUpdated = Assert.IsType<SchemaUpdatedEvent>(Assert.Single(harness.Published));
        Assert.Equal(tenantId, schemaUpdated.TenantId);
    }

    [Fact]
    public async Task ActivateAsync_UpsertsTheTenantsActivation()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var harness = new Harness();
        await harness.RegisterCoreAsync();
        await harness.RegisterOverlayAsync(SchemaLayer.Industry, "1.0.0-industry", 10);
        await harness.RegisterOverlayAsync(SchemaLayer.Company, "2.0.0-company", 5);
        await harness.ActivateAsync(tenantId, industryVersion: "1.0.0-industry");

        // Act
        await harness.ActivateAsync(tenantId, "1.0.0-industry", "2.0.0-company");

        // Assert
        await using var verification = new SchemaRegistryDbContext(harness.Options);
        var activation = Assert.Single(verification.Activations.ToList());
        Assert.Equal(tenantId, activation.TenantId);
        Assert.Equal("1.0.0-industry", activation.IndustryOverlayVersion);
        Assert.Equal("2.0.0-company", activation.CompanyOverlayVersion);
    }

    [Fact]
    public async Task ActivateAsync_UnknownOverlayVersion_ThrowsInvalidOperationException()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var harness = new Harness();
        await harness.RegisterCoreAsync();

        // Act + Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.ActivateAsync(tenantId, industryVersion: "1.0.0-industry"));
        await using var verification = new SchemaRegistryDbContext(harness.Options);
        Assert.Empty(verification.Activations);
        Assert.DoesNotContain(
            harness.Published,
            integrationEvent => integrationEvent is SchemaUpdatedEvent schemaUpdated && schemaUpdated.TenantId == tenantId);
    }

    [Fact]
    public async Task ActivateAsync_InactiveOverlayVersion_ThrowsInvalidOperationException()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var harness = new Harness();
        await harness.RegisterCoreAsync();
        await harness.RegisterOverlayAsync(SchemaLayer.Industry, "1.0.0-industry", 10, SchemaEntryStatus.Draft);

        // Act + Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.ActivateAsync(tenantId, industryVersion: "1.0.0-industry"));
        await using var verification = new SchemaRegistryDbContext(harness.Options);
        Assert.Empty(verification.Activations);
    }

    [Fact]
    public async Task ActivateAsync_ConflictingOverlay_IsRefusedWithoutSaving()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var harness = new Harness();
        await harness.RegisterCoreAsync(nameMaxLength: 5);
        await harness.RegisterOverlayAsync(SchemaLayer.Company, "2.0.0-company", 30);

        // Act + Assert
        var exception = await Assert.ThrowsAsync<SchemaCompositionConflictException>(
            () => harness.ActivateAsync(tenantId, companyVersion: "2.0.0-company"));
        var conflict = Assert.Single(exception.Conflicts);
        Assert.Equal("name", conflict.PropertyName);
        Assert.Equal("maxLength", conflict.Keyword);
        Assert.Equal(SchemaLayer.Company, conflict.Layer);
        await using var verification = new SchemaRegistryDbContext(harness.Options);
        Assert.Empty(verification.Activations);
    }

    [Fact]
    public async Task ActivateAsync_WithoutActiveCore_ThrowsKeyNotFoundException()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var harness = new Harness();

        // Act + Assert
        await Assert.ThrowsAsync<KeyNotFoundException>(() => harness.ActivateAsync(tenantId));
        Assert.Empty(harness.Published);
    }

    [Fact]
    public async Task GetEffectiveSchemaAsync_WithoutActiveCore_ThrowsKeyNotFoundException()
    {
        // Arrange
        var harness = new Harness();
        await harness.RegisterCoreAsync(status: SchemaEntryStatus.Draft);

        // Act + Assert
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Service.GetEffectiveSchemaAsync(Guid.NewGuid(), Module, Entity));
    }

    [Fact]
    public async Task GetEffectiveSchemaAsync_WithoutActivation_ComposesCoreAlone()
    {
        // Arrange
        var harness = new Harness();
        await harness.RegisterCoreAsync();

        // Act
        var effective = await harness.Service.GetEffectiveSchemaAsync(Guid.NewGuid(), Module, Entity);

        // Assert
        Assert.True(effective.IsValid);
        Assert.Equal("object", effective.Schema["type"]!.GetValue<string>());
        Assert.Equal(20, effective.Schema["properties"]!["name"]!["maxLength"]!.GetValue<int>());
        var nameAttribution = effective.Attribution.Single(attribution => attribution.PropertyName == "name");
        Assert.Equal(SchemaLayer.Core, nameAttribution.DeclaredBy);
    }

    [Fact]
    public async Task GetEffectiveSchemaAsync_PinnedOverlays_ApplyMostRestrictiveWins()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var harness = new Harness();
        await harness.RegisterCoreAsync();
        await harness.RegisterOverlayAsync(SchemaLayer.Industry, "1.0.0-industry", 10);
        await harness.RegisterOverlayAsync(SchemaLayer.Company, "2.0.0-company", 5);
        await harness.ActivateAsync(tenantId, "1.0.0-industry", "2.0.0-company");

        // Act
        var effective = await harness.Service.GetEffectiveSchemaAsync(tenantId, Module, Entity);

        // Assert
        Assert.True(effective.IsValid);
        Assert.Equal(5, effective.Schema["properties"]!["name"]!["maxLength"]!.GetValue<int>());
        var nameAttribution = effective.Attribution.Single(attribution => attribution.PropertyName == "name");
        Assert.Equal(2, nameAttribution.Contributions.Count);
    }

    [Fact]
    public async Task GetEffectiveSchemaAsync_CachesTheComposedResult()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var harness = new Harness();
        await harness.RegisterCoreAsync();
        var first = await harness.Service.GetEffectiveSchemaAsync(tenantId, Module, Entity);

        // Act
        var second = await harness.Service.GetEffectiveSchemaAsync(tenantId, Module, Entity);

        // Assert
        Assert.True(ReferenceEquals(first.Schema, second.Schema));

        // Act
        harness.Service.InvalidateCache(Module, Entity, tenantId);
        var third = await harness.Service.GetEffectiveSchemaAsync(tenantId, Module, Entity);

        // Assert
        Assert.False(ReferenceEquals(first.Schema, third.Schema));
    }

    [Fact]
    public async Task InvalidateCache_IsTenantScoped()
    {
        // Arrange
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var harness = new Harness();
        await harness.RegisterCoreAsync();
        var firstForA = await harness.Service.GetEffectiveSchemaAsync(tenantA, Module, Entity);
        var firstForB = await harness.Service.GetEffectiveSchemaAsync(tenantB, Module, Entity);

        // Act
        harness.Service.InvalidateCache(Module, Entity, tenantA);
        var secondForA = await harness.Service.GetEffectiveSchemaAsync(tenantA, Module, Entity);
        var secondForB = await harness.Service.GetEffectiveSchemaAsync(tenantB, Module, Entity);

        // Assert
        Assert.False(ReferenceEquals(firstForA.Schema, secondForA.Schema));
        Assert.True(ReferenceEquals(firstForB.Schema, secondForB.Schema));
    }

    [Fact]
    public async Task SchemaCacheInvalidationHandler_DropsCacheForTheEventScope()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var harness = new Harness();
        await harness.RegisterCoreAsync();
        var first = await harness.Service.GetEffectiveSchemaAsync(tenantId, Module, Entity);
        var handler = new SchemaCacheInvalidationHandler(
            harness.Cache, NullLogger<SchemaCacheInvalidationHandler>.Instance);

        // Act
        await handler.HandleAsync(new SchemaUpdatedEvent
        {
            Module = Module,
            Entity = Entity,
            TenantId = tenantId,
        });
        var second = await harness.Service.GetEffectiveSchemaAsync(tenantId, Module, Entity);

        // Assert
        Assert.False(ReferenceEquals(first.Schema, second.Schema));
    }

    [Fact]
    public async Task ValidateWriteAsync_ValidDocument_Passes()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var harness = new Harness();
        await harness.RegisterCoreAsync();

        // Act
        var outcome = await harness.Service.ValidateWriteAsync(tenantId, Module, Entity, ProductDocument());

        // Assert
        Assert.True(outcome.IsValid);
        Assert.Empty(outcome.Issues);
    }

    [Fact]
    public async Task ValidateWriteAsync_TightenedBound_ReportsJsonPointerPath()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var harness = new Harness();
        await harness.RegisterCoreAsync();
        await harness.RegisterOverlayAsync(SchemaLayer.Industry, "1.0.0-industry", 5);
        await harness.ActivateAsync(tenantId, industryVersion: "1.0.0-industry");

        // Act
        var outcome = await harness.Service.ValidateWriteAsync(
            tenantId, Module, Entity, ProductDocument(name: "twelve-chars"));

        // Assert
        Assert.False(outcome.IsValid);
        var issue = Assert.Single(outcome.Issues);
        Assert.Equal("/name", issue.InstancePath);
        Assert.Equal("maxLength", issue.Keyword);
        Assert.False(string.IsNullOrEmpty(issue.Message));
    }

    [Fact]
    public async Task ValidateWriteAsync_AssertsTheFormatKeyword()
    {
        // Arrange
        var tenantId = Guid.NewGuid();
        var harness = new Harness();
        await harness.RegisterCoreAsync();

        // Act
        var outcome = await harness.Service.ValidateWriteAsync(
            tenantId, Module, Entity, ProductDocument(email: "not-an-email"));

        // Assert
        Assert.False(outcome.IsValid);
        var issue = Assert.Single(outcome.Issues);
        Assert.Equal("/email", issue.InstancePath);
        Assert.Equal("format", issue.Keyword);
    }
}
