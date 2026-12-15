using ERP.Compliance;
using ERP.Host.Data;
using ERP.Host.Services.Compliance;
using ERP.SharedKernel.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for the compliance pack export (TDS v3.0 section 10.5,
/// milestone M18 part 4) and the two exit-criteria demos of #64: the
/// GDPR erasure drill demo (subject with contact mechanisms and a
/// legal hold, drilled through the real services, evidence verified in
/// the pack) and the NIS2/DORA register export demo (both clocks walked
/// in order, every register bundled).
/// </summary>
public class CompliancePackTests
{
    private sealed class Harness
    {
        public ComplianceDbContext ComplianceDb { get; }

        public ModelingDbContext ModelingDb { get; }

        public SchemaRegistryDbContext RegistryDb { get; }

        public Mock<IIntegrationEventBus> EventBus { get; }

        public List<IntegrationEvent> Published { get; }

        public DataMapService DataMap { get; }

        public ErasureService Erasure { get; }

        public RetentionService Retention { get; }

        public AuditService Audit { get; }

        public IncidentService Incidents { get; }

        public RiskRegisterService Risks { get; }

        public IctRegisterService Ict { get; }

        public AiRegisterService Ai { get; }

        public CompliancePackService Packs { get; }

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
            Erasure = new ErasureService(ComplianceDb, ModelingDb, EventBus.Object, NullLogger<ErasureService>.Instance);
            Retention = new RetentionService(ComplianceDb, NullLogger<RetentionService>.Instance);
            Audit = new AuditService(ComplianceDb, NullLogger<AuditService>.Instance);
            Incidents = new IncidentService(ComplianceDb, Audit, NullLogger<IncidentService>.Instance);
            Risks = new RiskRegisterService(ComplianceDb, Audit, NullLogger<RiskRegisterService>.Instance);
            Ict = new IctRegisterService(
                ComplianceDb, ModelingDb, Audit, NullLogger<IctRegisterService>.Instance);
            Ai = new AiRegisterService(ComplianceDb, Audit, NullLogger<AiRegisterService>.Instance);
            Packs = new CompliancePackService(
                ComplianceDb, DataMap, Incidents, Risks, Ict, Ai,
                NullLogger<CompliancePackService>.Instance);
        }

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

        public async Task<LegalContract> ContractAsync()
        {
            var contract = new LegalContract
            {
                Id = Guid.NewGuid(),
                ValidFrom = new DateOnly(2026, 1, 1),
                ValidTo = new DateOnly(2027, 1, 1),
                AutoRenew = false,
                CreatedAtUtc = DateTime.UtcNow,
            };
            ModelingDb.Contracts.Add(contract);
            await ModelingDb.SaveChangesAsync();
            return contract;
        }
    }

    // Exit criteria 1: the GDPR erasure drill demo.

    [Fact]
    public async Task ErasureDrillDemo_ErasesHoldsAuditsAndExportsTheEvidence()
    {
        // Arrange: one subject with two contact mechanisms and one
        // relationship, the relationship surface under a legal hold.
        var harness = new Harness();
        var tenantId = Guid.NewGuid();
        var party = Guid.NewGuid();
        var other = Guid.NewGuid();
        await harness.MechanismAsync(party, "email", "jane@example.com");
        await harness.MechanismAsync(party, "phone", "+45 12 34 56 78");
        await harness.RelationshipAsync(party, other);
        await harness.Erasure.AddLegalHoldAsync(
            "party", "relationship", tenantId, "pending fraud investigation");

        // Act: the GDPR Article 17 drill runs through the real service.
        var result = await harness.Erasure.ExecuteErasureAsync(
            party, tenantId, "lars", "GDPR Article 17 request");

        // Assert: the mechanisms are anonymized, the held relationship
        // keeps its attributes with the reason recorded.
        var mechanisms = await harness.ModelingDb.ContactMechanisms.ToListAsync();
        Assert.Equal(2, mechanisms.Count);
        Assert.All(mechanisms, mechanism =>
        {
            Assert.Equal("[anonymized]", mechanism.Value);
            Assert.Null(mechanism.ConsentBasis);
        });
        var relationship = Assert.Single(await harness.ModelingDb.Relationships.ToListAsync());
        Assert.NotNull(relationship.AttributesJson);
        Assert.Equal(2, result.Request.ExecutedSteps);
        Assert.Equal(1, result.Request.RetainedSteps);

        // Assert: the evidence trail. The audit store carries the
        // per-surface steps plus the subject-erased summary, and
        // SubjectErasedEvent tells the secondary stores to purge.
        var entries = await harness.Audit.ListAsync(tenantId, null, 20);
        Assert.Contains(entries, entry => entry.Action == "erasure-anonymize");
        Assert.Contains(entries, entry => entry.Action == "erasure-held");
        Assert.Contains(entries, entry => entry.Action == "subject-erased");
        var subjectErased = harness.Published.OfType<SubjectErasedEvent>().Single();
        Assert.Equal(party, subjectErased.PartyRef);
        Assert.Equal(2, subjectErased.ExecutedSteps);
        Assert.Equal(1, subjectErased.RetainedSteps);

        // Assert: the pack export carries the evidence record and the
        // audit summary, so the drill ships with the register.
        var pack = await harness.Packs.GenerateAsync(tenantId);
        var request = Assert.Single(pack.ErasureRequests);
        Assert.Equal(party, request.PartyRef);
        Assert.Equal("completed", request.Status);
        Assert.Contains("Retain", request.PlanJson);
        Assert.Equal(2, request.ExecutedSteps);
        Assert.Equal(1, request.RetainedSteps);
        var heldHold = Assert.Single(pack.LegalHolds);
        Assert.Equal("pending fraud investigation", heldHold.Reason);
        Assert.Contains(pack.AuditSummary.ActionCounts, count => count.Action == "subject-erased");
        Assert.Contains(pack.AuditSummary.RecentEntries, entry => entry.Action == "erasure-held");
    }

    // Exit criteria 2: the NIS2/DORA register export demo.

    [Fact]
    public async Task RegisterExportDemo_BundlesTheNis2DoraAndAiRegisters()
    {
        // Arrange: the registers are filled through the real services.
        var harness = new Harness();
        var tenantId = Guid.NewGuid();
        var contract = await harness.ContractAsync();
        var incident = await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Carrier outage", "major", DateOnly.FromDateTime(DateTime.UtcNow),
            "carrier link down", tenantId, "major-ict-incident", "lars");
        await harness.Incidents.MarkNis2ReportedAsync(incident.Id, "early-warning", "lars");
        await harness.Incidents.MarkNis2ReportedAsync(incident.Id, "notification", "lars");
        await harness.Incidents.MarkDoraReportedAsync(incident.Id, "lars");
        await harness.Risks.AddRiskEntryAsync(
            "manufacturing", "R1", "unvalidated machine input", "implemented", tenantId);
        await harness.Risks.AssessControlAsync(
            "manufacturing", "mfa-enforced", "effective", DateOnly.FromDateTime(DateTime.UtcNow),
            "lars", """{"checklist":"ok"}""", tenantId);
        await harness.Ict.AddServiceAsync(
            "Nordic Carrier A/S", "carrier link", "critical", contract.Id,
            """{"audit-rights":"annual"}""", tenantId);
        await harness.Ai.RegisterCapabilityAsync(
            "contract-qa-assistant", "transparency", "docs/ai/labeling.md", """{"dataset":"in-house"}""", tenantId);

        // Act: one export bundle for the tenant.
        var pack = await harness.Packs.GenerateAsync(tenantId);

        // Assert: the incident register with both clocks walked in
        // order, and the DORA notification sent once.
        var exportedIncident = Assert.Single(pack.Incidents);
        Assert.Equal("notified", exportedIncident.Nis2Status);
        Assert.Equal("notified", exportedIncident.DoraStatus);
        Assert.Equal("major-ict-incident", exportedIncident.DoraClassification);
        Assert.Empty(pack.OverdueSteps);

        // Assert: the risk, control, ICT and AI sections.
        var risk = Assert.Single(pack.RiskEntries);
        Assert.Equal("implemented", risk.ControlStatus);
        var assessment = Assert.Single(pack.ControlAssessments);
        Assert.Equal("effective", assessment.Status);
        var service = Assert.Single(pack.IctServices);
        Assert.Equal(contract.Id, service.ContractRef);
        var capability = Assert.Single(pack.AiCapabilities);
        Assert.Equal("transparency", capability.Tier);
        Assert.Equal("docs/ai/labeling.md", capability.TransparencyArtifactRef);

        // Assert: the audit summary carries every register write.
        Assert.Contains(pack.AuditSummary.ActionCounts, count => count.Action == "incident-registered");
        Assert.Contains(pack.AuditSummary.ActionCounts, count => count.Action == "nis2-notification-sent");
        Assert.Contains(pack.AuditSummary.ActionCounts, count => count.Action == "dora-initial-notification-sent");
        Assert.Contains(pack.AuditSummary.ActionCounts, count => count.Action == "ai-capability-registered");
    }

    // The bundle sections.

    [Fact]
    public async Task GenerateAsync_BundlesTheDataMapAndRetentionTable()
    {
        // Arrange
        var harness = new Harness();
        await harness.Retention.RegisterPolicyAsync(
            "contact-default", 365, "contract", "contact data kept for the contract term");

        // Act
        var pack = await harness.Packs.GenerateAsync(null);

        // Assert
        Assert.NotNull(pack.DataMap);
        var policy = Assert.Single(pack.RetentionPolicies);
        Assert.Equal("contact-default", policy.RetentionClass);
        Assert.Equal(365, policy.RetentionDays);
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow), pack.GeneratedOn);
    }

    [Fact]
    public async Task GenerateAsync_IsTenantScoped()
    {
        // Arrange
        var harness = new Harness();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Tenant A incident", "major", new DateOnly(2026, 12, 1), null, tenantA, null, "lars");
        await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Tenant B incident", "minor", new DateOnly(2026, 12, 1), null, tenantB, null, "lars");
        await harness.Ai.RegisterCapabilityAsync(
            "contract-qa-assistant", "transparency", null, null, tenantA);
        await harness.Ai.RegisterCapabilityAsync(
            "order-anomaly-scanner", "transparency", null, null, tenantB);
        await harness.Erasure.AddLegalHoldAsync("party", "contactMechanism", null, "host-wide dispute");
        await harness.Erasure.AddLegalHoldAsync("party", "relationship", tenantB, "tenant B dispute");

        // Act
        var pack = await harness.Packs.GenerateAsync(tenantA);

        // Assert: only tenant A's rows, plus the tenant-agnostic hold.
        var incident = Assert.Single(pack.Incidents);
        Assert.Equal("Tenant A incident", incident.Title);
        var capability = Assert.Single(pack.AiCapabilities);
        Assert.Equal("contract-qa-assistant", capability.Capability);
        var hold = Assert.Single(pack.LegalHolds);
        Assert.Equal("host-wide dispute", hold.Reason);

        // Assert: the audit summary counts only tenant A's entries
        // (its incident registration and its AI capability
        // registration) against every write made here.
        Assert.Equal(2, pack.AuditSummary.TotalEntries);
        Assert.Contains(pack.AuditSummary.ActionCounts, count => count.Action == "incident-registered");
    }

    [Fact]
    public async Task GenerateAsync_HostScopeListsEveryTenant()
    {
        // Arrange
        var harness = new Harness();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Tenant A incident", "major", new DateOnly(2026, 12, 1), null, tenantA, null, "lars");
        await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Tenant B incident", "minor", new DateOnly(2026, 12, 1), null, tenantB, null, "lars");

        // Act
        var pack = await harness.Packs.GenerateAsync(null);

        // Assert
        Assert.Equal(2, pack.Incidents.Count);
        Assert.Equal(2, pack.AuditSummary.TotalEntries);
        Assert.Null(pack.TenantId);
    }
}
