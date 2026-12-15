using System.Text.Json.Nodes;
using ERP.Compliance;
using ERP.Host.Data;
using ERP.Host.Services.Compliance;
using ERP.Host.Services.SchemaRegistry;
using ERP.SchemaRegistry;
using ERP.SharedKernel.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for the compliance pack services (TDS v3.0 section 10,
/// milestone M18): the retention policy table and clock, the legal holds,
/// the tenant-scoped audit store, the data map generated from the schema
/// registry, and the GDPR erasure drill over the M16 party surfaces.
/// </summary>
public class ComplianceServiceTests
{
    private static readonly Guid TenantA = new("11111111-1111-1111-1111-111111111111");

    private static readonly Guid TenantB = new("22222222-2222-2222-2222-222222222222");

    private sealed class Harness
    {
        public ComplianceDbContext Compliance { get; }

        public SchemaRegistryDbContext Registry { get; }

        public ModelingDbContext Modeling { get; }

        public Mock<IIntegrationEventBus> EventBus { get; }

        public List<IntegrationEvent> Published { get; }

        public RetentionPolicyService Retention { get; }

        public LegalHoldService Holds { get; }

        public AuditStore Audit { get; }

        public GdprService Gdpr { get; }

        public Harness()
        {
            Compliance = new ComplianceDbContext(
                new DbContextOptionsBuilder<ComplianceDbContext>()
                    .UseInMemoryDatabase("compliance-" + Guid.NewGuid().ToString("N"))
                    .Options);
            Registry = new SchemaRegistryDbContext(
                new DbContextOptionsBuilder<SchemaRegistryDbContext>()
                    .UseInMemoryDatabase("registry-" + Guid.NewGuid().ToString("N"))
                    .Options);
            Modeling = new ModelingDbContext(
                new DbContextOptionsBuilder<ModelingDbContext>()
                    .UseInMemoryDatabase("modeling-" + Guid.NewGuid().ToString("N"))
                    .Options);
            EventBus = new Mock<IIntegrationEventBus>();
            Published = new List<IntegrationEvent>();
            EventBus
                .Setup(bus => bus.PublishAsync(It.IsAny<IntegrationEvent>(), It.IsAny<CancellationToken>()))
                .Callback<IntegrationEvent, CancellationToken>((integrationEvent, _) => Published.Add(integrationEvent))
                .Returns(Task.CompletedTask);
            Retention = new RetentionPolicyService(Compliance, NullLogger<RetentionPolicyService>.Instance);
            Holds = new LegalHoldService(Compliance, NullLogger<LegalHoldService>.Instance);
            Audit = new AuditStore(Compliance, NullLogger<AuditStore>.Instance);
            var schemaRegistry = new SchemaRegistryService(
                Registry, EventBus.Object, new EffectiveSchemaCache(), NullLogger<SchemaRegistryService>.Instance);
            Gdpr = new GdprService(
                Compliance, Registry, schemaRegistry, Modeling, Audit, EventBus.Object, NullLogger<GdprService>.Instance);
        }

        public async Task RegisterActiveCoreSchemaAsync(string module, string entity, JsonObject schema)
        {
            Registry.Entries.Add(new SchemaRegistryEntry
            {
                Module = module,
                Entity = entity,
                Layer = SchemaLayer.Core,
                Version = "1.0.0",
                SchemaJson = schema.ToJsonString(),
                Status = SchemaEntryStatus.Active,
                Checksum = "test",
                CreatedAtUtc = DateTime.UtcNow,
            });
            await Registry.SaveChangesAsync();
        }

        public async Task<PartyContactMechanism> AddContactAsync(Guid partyRef, string value = "lars@example.com")
        {
            var row = new PartyContactMechanism
            {
                Id = Guid.NewGuid(),
                PartyRef = partyRef,
                Type = "email",
                Value = value,
                IsPrimary = true,
                ConsentBasis = "consent",
            };
            Modeling.ContactMechanisms.Add(row);
            await Modeling.SaveChangesAsync();
            return row;
        }

        public async Task<PartyRelationship> AddRelationshipAsync(
            Guid from, Guid to, string attributesJson = "{\"role\":\"customer\"}")
        {
            var row = new PartyRelationship
            {
                Id = Guid.NewGuid(),
                FromPartyRef = from,
                ToPartyRef = to,
                TypeCode = "customer-of",
                ValidFrom = new DateOnly(2026, 1, 1),
                AttributesJson = attributesJson,
            };
            Modeling.Relationships.Add(row);
            await Modeling.SaveChangesAsync();
            return row;
        }
    }

    private static JsonObject ContactSchema()
    {
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["value"] = new JsonObject
                {
                    ["type"] = "string",
                    [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "contact" },
                    [ErpAnnotations.DataOwner] = "privacy-team",
                    [ErpAnnotations.Retention] = "contact-default"
                }
            }
        };
    }

    private static JsonObject RelationshipSchema()
    {
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["attributes"] = new JsonObject
                {
                    ["type"] = "object",
                    [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "identifier" }
                }
            }
        };
    }

    private static JsonObject InvoiceSchema()
    {
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["buyerEmail"] = new JsonObject
                {
                    ["type"] = "string",
                    [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "identifier" }
                }
            }
        };
    }

    // Retention policies.

    [Fact]
    public async Task Retention_Upsert_ReplacesTheSameClassInPlace()
    {
        // Arrange
        var harness = new Harness();

        // Act
        await harness.Retention.UpsertAsync("contact-default", 365, "contract");
        await harness.Retention.UpsertAsync("contact-default", 90, "contract", "Shortened by policy.");

        // Assert
        var policies = await harness.Retention.ListAsync();
        var policy = Assert.Single(policies);
        Assert.Equal("contact-default", policy.RetentionClass);
        Assert.Equal(90, policy.RetentionDays);
        Assert.Equal("Shortened by policy.", policy.Description);
    }

    [Fact]
    public async Task Retention_Upsert_BlankClassRefused()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Retention.UpsertAsync(" ", 365));
    }

    [Fact]
    public async Task Retention_Upsert_NegativeDaysRefused()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Retention.UpsertAsync("contact-default", -1));
    }

    [Fact]
    public async Task Retention_Evaluate_ComputesDueOnFromThePolicy()
    {
        // Arrange
        var harness = new Harness();
        await harness.Retention.UpsertAsync("contact-default", 365, "contract");

        // Act
        var evaluation = await harness.Retention.EvaluateAsync("contact-default", new DateOnly(2026, 1, 1));

        // Assert
        Assert.Equal("contact-default", evaluation.RetentionClass);
        Assert.Equal(365, evaluation.RetentionDays);
        Assert.Equal("contract", evaluation.LegalBasis);
        Assert.Equal(new DateOnly(2027, 1, 1), evaluation.DueOn);
    }

    [Fact]
    public async Task Retention_Evaluate_UnknownClassThrows()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Retention.EvaluateAsync("unknown", new DateOnly(2026, 1, 1)));
    }

    // Legal holds.

    [Fact]
    public async Task Holds_AddThenRelease_ThenAddAgain()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var hold = await harness.Holds.AddAsync("party", "contactMechanism", "dispute with the subject", TenantA);
        var activeBefore = await harness.Holds.ListActiveAsync(TenantA);
        await harness.Holds.ReleaseAsync(hold.Id);
        var activeAfter = await harness.Holds.ListActiveAsync(TenantA);
        await harness.Holds.AddAsync("party", "contactMechanism", "new dispute", TenantA);

        // Assert
        Assert.Equal(1, activeBefore.Count);
        Assert.Empty(activeAfter);
        var readded = await harness.Holds.ListActiveAsync(TenantA);
        Assert.Single(readded);
    }

    [Fact]
    public async Task Holds_DuplicateActiveHoldRefused()
    {
        // Arrange
        var harness = new Harness();
        await harness.Holds.AddAsync("party", "contactMechanism", "dispute", TenantA);

        // Act + Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Holds.AddAsync("party", "contactMechanism", "another dispute", TenantA));
    }

    [Fact]
    public async Task Holds_ReleaseUnknownThrows()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Holds.ReleaseAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Holds_TenantScopedLists()
    {
        // Arrange
        var harness = new Harness();
        await harness.Holds.AddAsync("party", "contactMechanism", "dispute", TenantA);

        // Act
        var forA = await harness.Holds.ListActiveAsync(TenantA);
        var forB = await harness.Holds.ListActiveAsync(TenantB);

        // Assert
        Assert.Single(forA);
        Assert.Empty(forB);
    }

    // Audit store.

    [Fact]
    public async Task Audit_AppendThenQuery_FiltersByTimeEntityTypeAndTenant()
    {
        // Arrange
        var harness = new Harness();
        await harness.Audit.AppendAsync(TenantA, "registry-service", "schema-registered", "person", "1");
        await harness.Audit.AppendAsync(TenantA, "gdpr-drill", "erasure-drill", "contactMechanism", "2");
        await harness.Audit.AppendAsync(TenantB, "gdpr-drill", "erasure-drill", "contactMechanism", "3");

        // Act
        var forA = await harness.Audit.QueryAsync(TenantA);
        var drillsForA = await harness.Audit.QueryAsync(TenantA, entityType: "contactMechanism");
        var forB = await harness.Audit.QueryAsync(TenantB);
        var sinceTomorrow = await harness.Audit.QueryAsync(TenantA, fromUtc: DateTime.UtcNow.AddMinutes(1));

        // Assert
        Assert.Equal(2, forA.Count);
        Assert.Single(drillsForA);
        Assert.Single(forB);
        Assert.Empty(sinceTomorrow);
    }

    // Data map.

    [Fact]
    public async Task DataMap_CollectsAnnotationsFromActiveCoreSchemas()
    {
        // Arrange
        var harness = new Harness();
        await harness.RegisterActiveCoreSchemaAsync("party", "contactMechanism", ContactSchema());

        // Act
        var dataMap = await harness.Gdpr.BuildDataMapAsync(TenantA);

        // Assert
        var entry = Assert.Single(dataMap.Entries);
        Assert.Equal("party", entry.Module);
        Assert.Equal("contactMechanism", entry.Entity);
        Assert.Equal("value", entry.Path);
        Assert.Equal("contact", entry.Category);
        Assert.Equal("privacy-team", entry.DataOwner);
        Assert.Equal("contact-default", entry.RetentionClass);
    }

    [Fact]
    public async Task DataMap_IgnoresDraftSchemas()
    {
        // Arrange
        var harness = new Harness();
        harness.Registry.Entries.Add(new SchemaRegistryEntry
        {
            Module = "party",
            Entity = "contactMechanism",
            Layer = SchemaLayer.Core,
            Version = "1.0.0",
            SchemaJson = ContactSchema().ToJsonString(),
            Status = SchemaEntryStatus.Draft,
            Checksum = "test",
            CreatedAtUtc = DateTime.UtcNow,
        });
        await harness.Registry.SaveChangesAsync();

        // Act
        var dataMap = await harness.Gdpr.BuildDataMapAsync(TenantA);

        // Assert
        Assert.Empty(dataMap.Entries);
    }

    // Erasure drill.

    [Fact]
    public async Task ErasureDrill_AnonymizesContactsTombstonesRelationshipsAndAudits()
    {
        // Arrange
        var harness = new Harness();
        var subject = Guid.NewGuid();
        var other = Guid.NewGuid();
        await harness.RegisterActiveCoreSchemaAsync("party", "contactMechanism", ContactSchema());
        await harness.RegisterActiveCoreSchemaAsync("party", "relationship", RelationshipSchema());
        var subjectContact = await harness.AddContactAsync(subject);
        var otherContact = await harness.AddContactAsync(other);
        var subjectRelationship = await harness.AddRelationshipAsync(subject, other);
        var untouchedRelationship = await harness.AddRelationshipAsync(other, Guid.NewGuid());

        // Act
        var drill = await harness.Gdpr.RunErasureDrillAsync(subject, TenantA);

        // Assert
        var anonymized = await harness.Modeling.ContactMechanisms.SingleAsync(c => c.Id == subjectContact.Id);
        var untouchedContact = await harness.Modeling.ContactMechanisms.SingleAsync(c => c.Id == otherContact.Id);
        Assert.Equal("anonymized", anonymized.Value);
        Assert.Equal("lars@example.com", untouchedContact.Value);

        var tombstoned = await harness.Modeling.Relationships.SingleAsync(r => r.Id == subjectRelationship.Id);
        var untouched = await harness.Modeling.Relationships.SingleAsync(r => r.Id == untouchedRelationship.Id);
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow), tombstoned.ValidTo);
        Assert.Null(tombstoned.AttributesJson);
        Assert.Null(untouched.ValidTo);
        Assert.NotNull(untouched.AttributesJson);

        Assert.Contains("anonymized", drill.Result["executed"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("completed", drill.Record.Status);
        Assert.Contains("Anonymize", drill.Record.PlanJson, StringComparison.Ordinal);

        var audit = await harness.Audit.QueryAsync(TenantA);
        Assert.Contains(audit, entry => entry.Action == "erasure-drill" && entry.EntityType == "contactMechanism");
        Assert.Contains(audit, entry => entry.Action == "erasure-drill" && entry.EntityType == "relationship");
        var erased = harness.Published.OfType<SubjectErasedEvent>().Single(published => published.SubjectRef == subject);
        Assert.Equal(TenantA, erased.TenantId);

        var records = await harness.Gdpr.ListErasureRecordsAsync(TenantA);
        Assert.Single(records);
    }

    [Fact]
    public async Task ErasureDrill_LegalHoldRetainsTheHeldEntity()
    {
        // Arrange
        var harness = new Harness();
        var subject = Guid.NewGuid();
        await harness.RegisterActiveCoreSchemaAsync("party", "contactMechanism", ContactSchema());
        await harness.Holds.AddAsync("party", "contactMechanism", "dispute with the subject", TenantA);
        var contact = await harness.AddContactAsync(subject);

        // Act
        var drill = await harness.Gdpr.RunErasureDrillAsync(subject, TenantA);

        // Assert
        var retained = await harness.Modeling.ContactMechanisms.SingleAsync(c => c.Id == contact.Id);
        Assert.Equal("lars@example.com", retained.Value);
        Assert.Contains("retained", drill.Result["retained"]!.ToJsonString(), StringComparison.Ordinal);
        var audit = await harness.Audit.QueryAsync(TenantA);
        Assert.Contains(audit, entry => entry.Action == "erasure-drill-retained" && entry.EntityType == "contactMechanism");
    }

    [Fact]
    public async Task ErasureDrill_DeferredEntitiesWithoutExecutorsAreRecorded()
    {
        // Arrange
        var harness = new Harness();
        var subject = Guid.NewGuid();
        await harness.RegisterActiveCoreSchemaAsync("orders", "invoice", InvoiceSchema());

        // Act
        var drill = await harness.Gdpr.RunErasureDrillAsync(subject, TenantA);

        // Assert
        Assert.Contains("deferred", drill.Result["deferred"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("invoice", drill.Result["deferred"]!.ToJsonString(), StringComparison.Ordinal);
        var audit = await harness.Audit.QueryAsync(TenantA);
        Assert.Contains(audit, entry => entry.Action == "erasure-drill-deferred" && entry.EntityType == "invoice");
    }

    [Fact]
    public async Task ErasureDrill_EmptySubjectRefused()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Gdpr.RunErasureDrillAsync(Guid.Empty, TenantA));
    }

    [Fact]
    public async Task ErasureDrill_EmptyDataMapStillRunsAndRecords()
    {
        // Arrange
        var harness = new Harness();
        var subject = Guid.NewGuid();
        await harness.AddContactAsync(subject);

        // Act
        var drill = await harness.Gdpr.RunErasureDrillAsync(subject, TenantA);

        // Assert
        // No registered schemas means an empty plan: nothing to execute,
        // but the drill still records, audits nothing per-entity and
        // publishes the subject event for the secondary stores.
        Assert.Empty(drill.Plan.Steps);
        Assert.Equal("completed", drill.Record.Status);
        harness.Published.OfType<SubjectErasedEvent>().Single(published => published.SubjectRef == subject);
    }
}
