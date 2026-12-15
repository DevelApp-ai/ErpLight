using ERP.Compliance;
using ERP.Host.Data;
using ERP.Host.Services.Compliance;
using ERP.SchemaRegistry;
using ERP.SharedKernel.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for the host compliance services (TDS v3.0 section 10,
/// milestone M18): the GDPR data map generated from the schema registry
/// annotations, the erasure drill over the M16 party surfaces with legal
/// holds, audit trail and the SubjectErasedEvent, the retention policy
/// table with clock resolution, and the tenant-scoped audit store.
/// </summary>
public class ComplianceServiceTests
{
    private sealed class Harness
    {
        public ComplianceDbContext ComplianceDb { get; }

        public ModelingDbContext ModelingDb { get; }

        public SchemaRegistryDbContext RegistryDb { get; }

        public Mock<IIntegrationEventBus> EventBus { get; }

        public List<IntegrationEvent> Published { get; }

        public DataMapService DataMap { get; }

        public RetentionService Retention { get; }

        public ErasureService Erasure { get; }

        public AuditService Audit { get; }

        public Harness()
        {
            ComplianceDb = new ComplianceDbContext(new DbContextOptionsBuilder<ComplianceDbContext>()
                .UseInMemoryDatabase("compliance-" + Guid.NewGuid().ToString("N"))
                .Options);
            ModelingDb = new ModelingDbContext(new DbContextOptionsBuilder<ModelingDbContext>()
                .UseInMemoryDatabase("modeling-" + Guid.NewGuid().ToString("N"))
                .Options);
            RegistryDb = new SchemaRegistryDbContext(new DbContextOptionsBuilder<SchemaRegistryDbContext>()
                .UseInMemoryDatabase("schema-registry-" + Guid.NewGuid().ToString("N"))
                .Options);
            EventBus = new Mock<IIntegrationEventBus>();
            Published = new List<IntegrationEvent>();
            EventBus
                .Setup(bus => bus.PublishAsync(It.IsAny<IntegrationEvent>(), It.IsAny<CancellationToken>()))
                .Callback<IntegrationEvent, CancellationToken>((integrationEvent, _) => Published.Add(integrationEvent))
                .Returns(Task.CompletedTask);
            DataMap = new DataMapService(RegistryDb, NullLogger<DataMapService>.Instance);
            Retention = new RetentionService(ComplianceDb, NullLogger<RetentionService>.Instance);
            Erasure = new ErasureService(ComplianceDb, ModelingDb, EventBus.Object, NullLogger<ErasureService>.Instance);
            Audit = new AuditService(ComplianceDb, NullLogger<AuditService>.Instance);
        }

        public SchemaRegistryEntry Entry(string module, string entity, SchemaLayer layer, SchemaEntryStatus status, string schemaJson)
            => new()
            {
                Module = module,
                Entity = entity,
                Layer = layer,
                Version = "1.0.0",
                SchemaJson = schemaJson,
                Status = status,
                Checksum = "checksum",
                CreatedAtUtc = DateTime.UtcNow,
            };

        public async Task<PartyContactMechanism> MechanismAsync(Guid party, string type, string value)
        {
            var mechanism = new PartyContactMechanism
            {
                Id = Guid.NewGuid(),
                PartyRef = party,
                Type = type,
                Value = value,
                IsPrimary = false,
                ConsentBasis = "contract",
                ConsentGrantedOn = new DateOnly(2026, 1, 1),
                ConsentSource = "import",
                CreatedAtUtc = DateTime.UtcNow,
            };
            ModelingDb.ContactMechanisms.Add(mechanism);
            await ModelingDb.SaveChangesAsync();
            return mechanism;
        }

        public async Task<PartyRelationship> RelationshipAsync(Guid from, Guid to)
        {
            var relationship = new PartyRelationship
            {
                Id = Guid.NewGuid(),
                FromPartyRef = from,
                ToPartyRef = to,
                TypeCode = "parent-of",
                ValidFrom = new DateOnly(2026, 1, 1),
                AttributesJson = """{"nickname":"buddy"}""",
                CreatedAtUtc = DateTime.UtcNow,
            };
            ModelingDb.Relationships.Add(relationship);
            await ModelingDb.SaveChangesAsync();
            return relationship;
        }
    }

    // Data map.

    [Fact]
    public async Task DataMap_GeneratesEntriesFromActiveCoreSchemas()
    {
        // Arrange
        var harness = new Harness();
        harness.RegistryDb.Registry.Add(harness.Entry("party", "person", SchemaLayer.Core, SchemaEntryStatus.Active,
            """{"properties":{"email":{"type":"string","x-erplight.personal-data":{"category":"contact"},"x-erplight.data-owner":"privacy-team","x-erplight.retention":"contact-default"}}}"""));
        harness.RegistryDb.Registry.Add(harness.Entry("orders", "order", SchemaLayer.Core, SchemaEntryStatus.Active,
            """{"properties":{"total":{"type":"number"}}}"""));
        harness.RegistryDb.Registry.Add(harness.Entry("hr", "employee", SchemaLayer.Core, SchemaEntryStatus.Draft,
            """{"properties":{"cpr":{"type":"string","x-erplight.personal-data":{"category":"sensitive"}}}}"""));
        harness.RegistryDb.Registry.Add(harness.Entry("party", "person", SchemaLayer.Industry, SchemaEntryStatus.Active,
            """{"properties":{"nickname":{"type":"string","x-erplight.personal-data":{"category":"identifier"}}}}"""));
        await harness.RegistryDb.SaveChangesAsync();

        // Act
        var document = await harness.DataMap.GenerateAsync();

        // Assert
        var entry = Assert.Single(document.Entries);
        Assert.Equal("party", entry.Module);
        Assert.Equal("person", entry.Entity);
        Assert.Equal("email", entry.Path);
        Assert.Equal("contact", entry.Category);
        Assert.Equal("privacy-team", entry.DataOwner);
        Assert.Equal("contact-default", entry.RetentionClass);
    }

    [Fact]
    public async Task DataMap_EmptyRegistry_ReturnsEmptyDocument()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var document = await harness.DataMap.GenerateAsync();

        // Assert
        Assert.Empty(document.Entries);
    }

    [Fact]
    public async Task DataMap_MalformedAnnotation_Refused()
    {
        // Arrange
        var harness = new Harness();
        harness.RegistryDb.Registry.Add(harness.Entry("party", "person", SchemaLayer.Core, SchemaEntryStatus.Active,
            """{"properties":{"email":{"type":"string","x-erplight.personal-data":"contact"}}}"""));
        await harness.RegistryDb.SaveChangesAsync();

        // Act + Assert
        await Assert.ThrowsAsync<ArgumentException>(() => harness.DataMap.GenerateAsync());
    }

    // Erasure drill.

    [Fact]
    public async Task Erasure_AnonymizesContactMechanisms_And_TombstonesRelationshipAttributes()
    {
        // Arrange
        var harness = new Harness();
        var party = Guid.NewGuid();
        await harness.MechanismAsync(party, "email", "somebody@example.dk");
        await harness.MechanismAsync(party, "phone", "+45 12 34 56 78");
        await harness.RelationshipAsync(party, Guid.NewGuid());

        // Act
        var result = await harness.Erasure.ExecuteErasureAsync(party, null, "lars");

        // Assert
        Assert.Equal("completed", result.Request.Status);
        Assert.Equal(3, result.Request.ExecutedSteps);
        Assert.Equal(0, result.Request.RetainedSteps);
        var mechanisms = await harness.ModelingDb.ContactMechanisms.ToListAsync();
        Assert.Equal(2, mechanisms.Count);
        Assert.All(mechanisms, mechanism =>
        {
            Assert.Equal("[anonymized]", mechanism.Value);
            Assert.Null(mechanism.ConsentBasis);
            Assert.Null(mechanism.ConsentGrantedOn);
            Assert.Null(mechanism.ConsentSource);
        });
        var relationships = await harness.ModelingDb.Relationships.ToListAsync();
        var relationship = Assert.Single(relationships);
        Assert.Null(relationship.AttributesJson);
    }

    [Fact]
    public async Task Erasure_LegalHold_RetainsTheSurface_WithTheReasonAudited()
    {
        // Arrange
        var harness = new Harness();
        var party = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        await harness.MechanismAsync(party, "email", "somebody@example.dk");
        await harness.Erasure.AddLegalHoldAsync("party", "contactMechanism", tenant, "open invoice dispute");

        // Act
        var result = await harness.Erasure.ExecuteErasureAsync(party, tenant, "lars");

        // Assert
        Assert.Equal(1, result.Request.RetainedSteps);
        Assert.Equal(0, result.Request.ExecutedSteps);
        var mechanism = Assert.Single(await harness.ModelingDb.ContactMechanisms.ToListAsync());
        Assert.Equal("somebody@example.dk", mechanism.Value);
        Assert.Equal("contract", mechanism.ConsentBasis);
        var audit = await harness.ComplianceDb.AuditEntries.ToListAsync();
        Assert.Contains(audit, entry => entry.Action == "erasure-held" && entry.Entity == "contactMechanism");
        Assert.Contains(audit, entry => entry.Action == "subject-erased");
    }

    [Fact]
    public async Task Erasure_TenantScopedHold_DoesNotBlockOtherTenants()
    {
        // Arrange
        var harness = new Harness();
        var party = Guid.NewGuid();
        await harness.MechanismAsync(party, "email", "somebody@example.dk");
        await harness.Erasure.AddLegalHoldAsync("party", "contactMechanism", Guid.NewGuid(), "open invoice dispute");

        // Act
        var result = await harness.Erasure.ExecuteErasureAsync(party, Guid.NewGuid(), "lars");

        // Assert
        Assert.Equal(1, result.Request.ExecutedSteps);
        Assert.Equal(0, result.Request.RetainedSteps);
        var mechanism = Assert.Single(await harness.ModelingDb.ContactMechanisms.ToListAsync());
        Assert.Equal("[anonymized]", mechanism.Value);
    }

    [Fact]
    public async Task Erasure_RecordsAuditTrail_AndPublishesSubjectErasedEvent()
    {
        // Arrange
        var harness = new Harness();
        var party = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        await harness.MechanismAsync(party, "email", "somebody@example.dk");
        await harness.RelationshipAsync(party, Guid.NewGuid());

        // Act
        await harness.Erasure.ExecuteErasureAsync(party, tenant, "lars");

        // Assert
        var audit = await harness.ComplianceDb.AuditEntries
            .Where(entry => entry.TenantId == tenant)
            .ToListAsync();
        Assert.Equal(3, audit.Count);
        Assert.All(audit, entry => Assert.Equal("lars", entry.Actor));
        Assert.All(audit, entry => Assert.Equal("compliance-log", entry.RetentionClass));
        var subjectErased = harness.Published.OfType<SubjectErasedEvent>().Single();
        Assert.Equal(party, subjectErased.PartyRef);
        Assert.Equal(tenant, subjectErased.TenantId);
        Assert.Equal("lars", subjectErased.RequestedBy);
        Assert.Equal(2, subjectErased.ExecutedSteps);
    }

    [Fact]
    public async Task Erasure_SubjectWithoutRows_CompletesWithEmptyPlan()
    {
        // Arrange
        var harness = new Harness();
        var party = Guid.NewGuid();

        // Act
        var result = await harness.Erasure.ExecuteErasureAsync(party, null, "lars");

        // Assert
        Assert.Empty(result.Plan.Steps);
        Assert.Equal(0, result.Request.ExecutedSteps);
        Assert.Equal("completed", result.Request.Status);
        Assert.Single(harness.Published.OfType<SubjectErasedEvent>());
    }

    [Fact]
    public async Task Erasure_RequestIsQueryable_WithThePlanDocumented()
    {
        // Arrange
        var harness = new Harness();
        var party = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        await harness.MechanismAsync(party, "email", "somebody@example.dk");
        var executed = await harness.Erasure.ExecuteErasureAsync(party, tenant, "lars");

        // Act
        var fetched = await harness.Erasure.GetRequestAsync(executed.Request.Id);
        var tenantRequests = await harness.Erasure.ListRequestsAsync(tenant);
        var otherTenantRequests = await harness.Erasure.ListRequestsAsync(Guid.NewGuid());

        // Assert
        Assert.Equal(executed.Request.Id, fetched.Id);
        Assert.Contains("outbox-history", fetched.PlanJson, StringComparison.Ordinal);
        Assert.Contains("backups", fetched.PlanJson, StringComparison.Ordinal);
        Assert.Single(tenantRequests);
        Assert.Empty(otherTenantRequests);
    }

    [Fact]
    public async Task Erasure_BlankRequester_Refused()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => harness.Erasure.ExecuteErasureAsync(Guid.NewGuid(), null, " "));
    }

    [Fact]
    public async Task LegalHolds_DuplicateScope_Refused()
    {
        // Arrange
        var harness = new Harness();
        await harness.Erasure.AddLegalHoldAsync("orders", "invoice", null, "tax audit");

        // Act + Assert
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Erasure.AddLegalHoldAsync("orders", "invoice", null, "tax audit"));
        Assert.Contains("already exists", error.Message);
    }

    [Fact]
    public async Task LegalHolds_ListIncludesTenantAgnosticHolds()
    {
        // Arrange
        var harness = new Harness();
        var tenant = Guid.NewGuid();
        await harness.Erasure.AddLegalHoldAsync("orders", "invoice", tenant, "tax audit");
        await harness.Erasure.AddLegalHoldAsync("party", "person", null, "litigation");

        // Act
        var holds = await harness.Erasure.ListLegalHoldsAsync(tenant);

        // Assert
        Assert.Equal(2, holds.Count);
    }

    // Retention.

    [Fact]
    public async Task Retention_RegisterPolicy_UpsertsInPlace()
    {
        // Arrange
        var harness = new Harness();
        await harness.Retention.RegisterPolicyAsync("contact-default", 365, "contract");

        // Act
        await harness.Retention.RegisterPolicyAsync("contact-default", 90);
        var policies = await harness.Retention.ListPoliciesAsync();

        // Assert
        var policy = Assert.Single(policies);
        Assert.Equal(90, policy.RetentionDays);
        Assert.Null(policy.LegalBasis);
    }

    [Fact]
    public async Task Retention_NegativePeriod_Refused()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Retention.RegisterPolicyAsync("contact-default", -1));
    }

    [Fact]
    public async Task Retention_Evaluate_ResolvesTheDueOnDate()
    {
        // Arrange
        var harness = new Harness();
        await harness.Retention.RegisterPolicyAsync("contact-default", 365, "contract");

        // Act
        var evaluation = await harness.Retention.EvaluateAsync("contact-default", new DateOnly(2026, 1, 1));

        // Assert
        Assert.Equal(new DateOnly(2027, 1, 1), evaluation.DueOn);
        Assert.Equal("contract", evaluation.LegalBasis);
        Assert.True(evaluation.IsPastRetention(new DateOnly(2027, 6, 1)));
    }

    [Fact]
    public async Task Retention_EvaluateUnknownClass_Throws()
    {
        // Arrange
        var harness = new Harness();
        await harness.Retention.RegisterPolicyAsync("contact-default", 365);

        // Act + Assert
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Retention.EvaluateAsync("unknown-class", new DateOnly(2026, 1, 1)));
    }

    [Fact]
    public async Task Retention_ListPolicies_OrdersByClass()
    {
        // Arrange
        var harness = new Harness();
        await harness.Retention.RegisterPolicyAsync("z-class", 30);
        await harness.Retention.RegisterPolicyAsync("a-class", 365);

        // Act
        var policies = await harness.Retention.ListPoliciesAsync();

        // Assert
        Assert.Equal(new[] { "a-class", "z-class" }, policies.Select(policy => policy.RetentionClass));
    }

    // Audit store.

    [Fact]
    public async Task Audit_RecordAndList_TenantScoped()
    {
        // Arrange
        var harness = new Harness();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        await harness.Audit.RecordAsync("lars", "erasure-anonymize", "party", "contactMechanism", Guid.NewGuid(), null, tenantA, "compliance-log");
        await harness.Audit.RecordAsync("lars", "erasure-held", "party", "contactMechanism", Guid.NewGuid(), null, tenantA, "compliance-log");
        await harness.Audit.RecordAsync("mia", "incident-registered", "ops", "incident", null, null, tenantB, null);

        // Act
        var tenantAEntries = await harness.Audit.ListAsync(tenantA, null, 100);
        var allEntries = await harness.Audit.ListAsync(null, null, 100);
        var partyEntries = await harness.Audit.ListAsync(null, "party", 100);

        // Assert
        Assert.Equal(2, tenantAEntries.Count);
        Assert.Equal(3, allEntries.Count);
        Assert.Equal(2, partyEntries.Count);
        Assert.All(tenantAEntries, entry => Assert.Equal(tenantA, entry.TenantId));
        Assert.All(allEntries, entry => Assert.NotEqual(default, entry.OccurredAtUtc));
    }

    [Fact]
    public async Task Audit_BlankActor_Refused()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => harness.Audit.RecordAsync(" ", "erasure-anonymize", "party", "contactMechanism", null, null, null, null));
    }
}
