using ERP.Host.Data;
using ERP.Host.Services.Compliance;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for the host compliance registers (TDS v3.0 sections 10.2
/// to 10.4, milestone M18 part 3): the NIS2/DORA incident register with
/// its computed reporting clocks, the module risk register with the
/// control self-assessments, the DORA ICT services register linked to
/// the M16 contract register, and the AI register with its tier rules.
/// Every write lands in the audit store through the part 2 audit surface.
/// </summary>
public class ComplianceRegisterServiceTests
{
    private sealed class Harness
    {
        public ComplianceDbContext ComplianceDb { get; }

        public ModelingDbContext ModelingDb { get; }

        public AuditService Audit { get; }

        public IncidentService Incidents { get; }

        public RiskRegisterService Risks { get; }

        public IctRegisterService Ict { get; }

        public AiRegisterService Ai { get; }

        public Harness()
        {
            ComplianceDb = new ComplianceDbContext(new DbContextOptionsBuilder<ComplianceDbContext>()
                .UseInMemoryDatabase("compliance-" + Guid.NewGuid().ToString("N"))
                .Options);
            ModelingDb = new ModelingDbContext(new DbContextOptionsBuilder<ModelingDbContext>()
                .UseInMemoryDatabase("modeling-" + Guid.NewGuid().ToString("N"))
                .Options);
            Audit = new AuditService(ComplianceDb, NullLogger<AuditService>.Instance);
            Incidents = new IncidentService(ComplianceDb, Audit, NullLogger<IncidentService>.Instance);
            Risks = new RiskRegisterService(ComplianceDb, Audit, NullLogger<RiskRegisterService>.Instance);
            Ict = new IctRegisterService(
                ComplianceDb, ModelingDb, Audit, NullLogger<IctRegisterService>.Instance);
            Ai = new AiRegisterService(ComplianceDb, Audit, NullLogger<AiRegisterService>.Instance);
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

    // Incident register.

    [Fact]
    public async Task RegisterIncident_ComputesTheNis2Clock()
    {
        // Arrange
        var harness = new Harness();
        var detected = new DateOnly(2026, 12, 15);

        // Act
        var incident = await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Order API outage", "major", detected, "users affected", null, null, "lars");

        // Assert
        Assert.Equal(detected, incident.DetectedOn);
        Assert.Equal(new DateOnly(2026, 12, 16), incident.EarlyWarningDueOn);
        Assert.Equal(new DateOnly(2026, 12, 18), incident.NotificationDueOn);
        Assert.Equal(new DateOnly(2027, 1, 15), incident.FinalReportDueOn);
        Assert.Equal("detected", incident.Nis2Status);
        Assert.Null(incident.DoraClassification);
        Assert.Null(incident.DoraStatus);
        Assert.Null(incident.DoraReportDueOn);
    }

    [Fact]
    public async Task RegisterIncident_WithDoraClassification_ComputesTheDoraClock()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var incident = await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Carrier outage", "major", new DateOnly(2026, 12, 15), null, null,
            "major-ict-incident", "lars");

        // Assert
        Assert.Equal("major-ict-incident", incident.DoraClassification);
        Assert.Equal("classified", incident.DoraStatus);
        Assert.Equal(new DateOnly(2026, 12, 16), incident.DoraReportDueOn);
    }

    [Fact]
    public async Task RegisterIncident_RecordsTheRegistrationInTheAuditStore()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var incident = await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Order API outage", "major", new DateOnly(2026, 12, 15), null, null, null, "lars");

        // Assert
        var entries = await harness.Audit.ListAsync(null, "manufacturing", 10);
        var entry = entries.Single(candidate => candidate.Action == "incident-registered");
        Assert.Equal("lars", entry.Actor);
        Assert.Equal(incident.Id, entry.RecordId);
        Assert.Equal("compliance-log", entry.RetentionClass);
    }

    [Fact]
    public async Task GetIncident_UnknownIncident_ThrowsKeyNotFound()
    {
        // Arrange
        var harness = new Harness();

        // Act and assert
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Incidents.GetIncidentAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task MarkNis2Reported_WalksTheStepsInOrder()
    {
        // Arrange
        var harness = new Harness();
        var incident = await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Order API outage", "major", new DateOnly(2026, 12, 15), null, null, null, "lars");

        // Act and assert
        await harness.Incidents.MarkNis2ReportedAsync(incident.Id, "early-warning", "lars");
        Assert.Equal("early-warning-sent", (await harness.Incidents.GetIncidentAsync(incident.Id)).Nis2Status);
        await harness.Incidents.MarkNis2ReportedAsync(incident.Id, "notification", "lars");
        Assert.Equal("notified", (await harness.Incidents.GetIncidentAsync(incident.Id)).Nis2Status);
        await harness.Incidents.MarkNis2ReportedAsync(incident.Id, "final-report", "lars");
        Assert.Equal("final-report-sent", (await harness.Incidents.GetIncidentAsync(incident.Id)).Nis2Status);
    }

    [Fact]
    public async Task MarkNis2Reported_OutOfOrderStep_IsRefused()
    {
        // Arrange
        var harness = new Harness();
        var incident = await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Order API outage", "major", new DateOnly(2026, 12, 15), null, null, null, "lars");

        // Act and assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Incidents.MarkNis2ReportedAsync(incident.Id, "notification", "lars"));
    }

    [Fact]
    public async Task MarkNis2Reported_UnknownStep_ThrowsArgument()
    {
        // Arrange
        var harness = new Harness();
        var incident = await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Order API outage", "major", new DateOnly(2026, 12, 15), null, null, null, "lars");

        // Act and assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => harness.Incidents.MarkNis2ReportedAsync(incident.Id, "press-release", "lars"));
    }

    [Fact]
    public async Task MarkDoraReported_UnclassifiedIncident_IsRefused()
    {
        // Arrange
        var harness = new Harness();
        var incident = await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Order API outage", "major", new DateOnly(2026, 12, 15), null, null, null, "lars");

        // Act and assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Incidents.MarkDoraReportedAsync(incident.Id, "lars"));
    }

    [Fact]
    public async Task MarkDoraReported_SecondNotification_IsRefused()
    {
        // Arrange
        var harness = new Harness();
        var incident = await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Carrier outage", "major", new DateOnly(2026, 12, 15), null, null,
            "major-ict-incident", "lars");
        await harness.Incidents.MarkDoraReportedAsync(incident.Id, "lars");

        // Act and assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Incidents.MarkDoraReportedAsync(incident.Id, "lars"));
    }

    [Fact]
    public async Task ListOverdue_WalksTheNis2StepsUntilClosed()
    {
        // Arrange
        var harness = new Harness();
        var incident = await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Order API outage", "major", new DateOnly(2026, 12, 1), null, null, null, "lars");

        // Act and assert: detected past the early-warning day.
        var overdue = await harness.Incidents.ListOverdueAsync(new DateOnly(2026, 12, 3), null);
        var step = Assert.Single(overdue);
        Assert.Equal("early-warning", step.DueStep);
        Assert.Equal(new DateOnly(2026, 12, 2), step.DueOn);

        // Early warning sent: the notification becomes the first pending step.
        await harness.Incidents.MarkNis2ReportedAsync(incident.Id, "early-warning", "lars");
        overdue = await harness.Incidents.ListOverdueAsync(new DateOnly(2026, 12, 5), null);
        step = Assert.Single(overdue);
        Assert.Equal("notification", step.DueStep);

        // Notified: the final report becomes the first pending step.
        await harness.Incidents.MarkNis2ReportedAsync(incident.Id, "notification", "lars");
        overdue = await harness.Incidents.ListOverdueAsync(new DateOnly(2027, 1, 5), null);
        step = Assert.Single(overdue);
        Assert.Equal("final-report", step.DueStep);

        // Final report sent: the incident is closed and never listed again.
        await harness.Incidents.MarkNis2ReportedAsync(incident.Id, "final-report", "lars");
        overdue = await harness.Incidents.ListOverdueAsync(new DateOnly(2027, 6, 1), null);
        Assert.Empty(overdue);
    }

    [Fact]
    public async Task ListOverdue_ListsDoraIndependentlyOfNis2()
    {
        // Arrange
        var harness = new Harness();
        await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Carrier outage", "major", new DateOnly(2026, 12, 1), null, null,
            "major-ict-incident", "lars");

        // Act: both the NIS2 early warning and the DORA initial
        // notification are past due.
        var overdue = await harness.Incidents.ListOverdueAsync(new DateOnly(2026, 12, 3), null);

        // Assert
        Assert.Equal(2, overdue.Count);
        Assert.Contains(overdue, item => item.DueStep == "early-warning");
        Assert.Contains(overdue, item => item.DueStep == "dora-initial-notification");
    }

    [Fact]
    public async Task ListIncidents_IsTenantScoped()
    {
        // Arrange
        var harness = new Harness();
        var tenantId = Guid.NewGuid();
        await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Tenant incident", "major", new DateOnly(2026, 12, 15), null, tenantId, null, "lars");
        await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Host incident", "minor", new DateOnly(2026, 12, 15), null, null, null, "lars");

        // Act
        var tenantIncidents = await harness.Incidents.ListIncidentsAsync(tenantId);
        var allIncidents = await harness.Incidents.ListIncidentsAsync(null);

        // Assert
        var incident = Assert.Single(tenantIncidents);
        Assert.Equal("Tenant incident", incident.Title);
        Assert.Equal(2, allIncidents.Count);
    }

    // Risk register.

    [Fact]
    public async Task AddRiskEntry_DuplicateRiskCode_IsRefused()
    {
        // Arrange
        var harness = new Harness();
        await harness.Risks.AddRiskEntryAsync(
            "manufacturing", "R1", "unvalidated machine input", "planned", null);

        // Act and assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Risks.AddRiskEntryAsync(
                "manufacturing", "R1", "duplicate entry", "planned", null));
    }

    [Fact]
    public async Task AddRiskEntry_InvalidControlStatus_ThrowsArgument()
    {
        // Arrange
        var harness = new Harness();

        // Act and assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => harness.Risks.AddRiskEntryAsync(
                "manufacturing", "R1", "unvalidated machine input", "wishful-thinking", null));
    }

    [Fact]
    public async Task AssessControl_RecordsTheAssessment()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var assessment = await harness.Risks.AssessControlAsync(
            "manufacturing", "mfa-enforced", "effective", new DateOnly(2026, 12, 15), "lars",
            """{"checklist":"ok"}""", null);

        // Assert
        Assert.Equal("effective", assessment.Status);
        Assert.Equal(new DateOnly(2026, 12, 15), assessment.AssessedOn);
        var entries = await harness.Audit.ListAsync(null, "manufacturing", 10);
        Assert.Contains(entries, entry => entry.Action == "control-assessed" && entry.Actor == "lars");
    }

    [Fact]
    public async Task AssessControl_InvalidStatus_ThrowsArgument()
    {
        // Arrange
        var harness = new Harness();

        // Act and assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => harness.Risks.AssessControlAsync(
                "manufacturing", "mfa-enforced", "excellent", new DateOnly(2026, 12, 15), "lars", null, null));
    }

    // ICT services register.

    [Fact]
    public async Task AddIctService_WithLinkedContract_RegistersTheService()
    {
        // Arrange
        var harness = new Harness();
        var contract = await harness.ContractAsync();

        // Act
        var service = await harness.Ict.AddServiceAsync(
            "Nordic Hosting A/S", "primary hosting", "critical", contract.Id,
            """{"audit-rights":"annual"}""", null);

        // Assert
        Assert.Equal(contract.Id, service.ContractRef);
        Assert.Equal("critical", service.Criticality);
    }

    [Fact]
    public async Task AddIctService_UnknownContract_ThrowsKeyNotFound()
    {
        // Arrange
        var harness = new Harness();

        // Act and assert
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Ict.AddServiceAsync(
                "Nordic Hosting A/S", "primary hosting", "critical", Guid.NewGuid(), null, null));
    }

    [Fact]
    public async Task AddIctService_WithoutContract_RegistersTheService()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var service = await harness.Ict.AddServiceAsync(
            "Nordic Carrier A/S", "site connectivity", "supporting", null, null, null);

        // Assert
        Assert.Null(service.ContractRef);
        var entries = await harness.Audit.ListAsync(null, "compliance", 10);
        Assert.Contains(entries, entry => entry.Action == "ict-service-registered");
    }

    [Fact]
    public async Task AddIctService_InvalidCriticality_ThrowsArgument()
    {
        // Arrange
        var harness = new Harness();

        // Act and assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => harness.Ict.AddServiceAsync(
                "Nordic Hosting A/S", "primary hosting", "nice-to-have", null, null, null));
    }

    // AI register.

    [Fact]
    public async Task RegisterAiCapability_TransparencyTier_RegistersTheCapability()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var entry = await harness.Ai.RegisterCapabilityAsync(
            "contract-qa-assistant", "transparency", "docs/ai/labeling.md", """{"dataset":"in-house"}""", null);

        // Assert
        Assert.Equal("transparency", entry.Tier);
        var entries = await harness.Audit.ListAsync(null, "compliance", 10);
        Assert.Contains(entries, candidate => candidate.Action == "ai-capability-registered");
    }

    [Fact]
    public async Task RegisterAiCapability_ProhibitedTier_IsRefused()
    {
        // Arrange
        var harness = new Harness();

        // Act and assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Ai.RegisterCapabilityAsync("social-scoring", "prohibited", null, null, null));
        Assert.Contains("must not run", exception.Message);
    }

    [Fact]
    public async Task RegisterAiCapability_UnknownTier_ThrowsArgument()
    {
        // Arrange
        var harness = new Harness();

        // Act and assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => harness.Ai.RegisterCapabilityAsync("contract-qa-assistant", "low-risk", null, null, null));
    }

    [Fact]
    public async Task RegisterAiCapability_DuplicateCapability_IsRefused()
    {
        // Arrange
        var harness = new Harness();
        await harness.Ai.RegisterCapabilityAsync(
            "contract-qa-assistant", "transparency", null, null, null);

        // Act and assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Ai.RegisterCapabilityAsync(
                "contract-qa-assistant", "transparency", null, null, null));
    }

    [Fact]
    public async Task RegisterAiCapability_SameCapabilityForAnotherTenant_IsAllowed()
    {
        // Arrange
        var harness = new Harness();
        await harness.Ai.RegisterCapabilityAsync(
            "contract-qa-assistant", "transparency", null, null, null);

        // Act
        var entry = await harness.Ai.RegisterCapabilityAsync(
            "contract-qa-assistant", "transparency", null, null, Guid.NewGuid());

        // Assert
        Assert.NotEqual(Guid.Empty, entry.Id);
        var all = await harness.Ai.ListAsync(null);
        Assert.Equal(2, all.Count);
    }
}
