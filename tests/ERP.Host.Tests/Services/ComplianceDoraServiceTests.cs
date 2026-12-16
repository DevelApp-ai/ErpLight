using ERP.Host.Data;
using ERP.Host.Services.Compliance;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for the DORA deep pack (TDS v3.0 section 10.3, milestone
/// M20 part 3): the resilience-testing records and the DORA register
/// export assembled from the M18 registers. The DORA register demo of
/// the M20 exit criteria runs here end to end through the real
/// services: register entries, then generate the register and verify
/// the bundle.
/// </summary>
public class ComplianceDoraServiceTests
{
    private sealed class Harness
    {
        public ComplianceDbContext ComplianceDb { get; }

        public ModelingDbContext ModelingDb { get; }

        public AuditService Audit { get; }

        public IncidentService Incidents { get; }

        public RiskRegisterService Risks { get; }

        public IctRegisterService Ict { get; }

        public ResilienceTestService Tests { get; }

        public DoraRegisterService Dora { get; }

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
            Tests = new ResilienceTestService(ComplianceDb, Audit, NullLogger<ResilienceTestService>.Instance);
            Dora = new DoraRegisterService(
                Incidents, Risks, Ict, Tests, NullLogger<DoraRegisterService>.Instance);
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

    // Resilience-testing records.

    [Fact]
    public async Task RecordTest_StoresTheRowAndRecordsTheAuditEntry()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var test = await harness.Tests.RecordTestAsync(
            "financialservices", "backup-restore", "passed", new DateOnly(2026, 12, 10),
            "lars", "{\"gaps\":[]}", null);

        // Assert
        Assert.Equal("financialservices", test.Module);
        Assert.Equal("backup-restore", test.ScenarioName);
        Assert.Equal("passed", test.Outcome);
        Assert.Equal(new DateOnly(2026, 12, 10), test.TestedOn);
        Assert.Equal("lars", test.TestedBy);
        var entries = await harness.Audit.ListAsync(null, "financialservices", 10);
        var entry = entries.Single(candidate => candidate.Action == "resilience-test-recorded");
        Assert.Equal("lars", entry.Actor);
        Assert.Equal(test.Id, entry.RecordId);
        Assert.Equal("compliance-log", entry.RetentionClass);
    }

    [Fact]
    public async Task RecordTest_InvalidOutcome_ThrowsArgument()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        await Assert.ThrowsAsync<ArgumentException>(() => harness.Tests.RecordTestAsync(
            "financialservices", "backup-restore", "crashed", new DateOnly(2026, 12, 10),
            "lars", null, null));
        Assert.Empty(await harness.Tests.ListTestsAsync(null));
    }

    [Fact]
    public async Task RecordTest_BlankScenario_ThrowsArgument()
    {
        // Arrange
        var harness = new Harness();

        // Act + Assert
        await Assert.ThrowsAsync<ArgumentException>(() => harness.Tests.RecordTestAsync(
            "financialservices", " ", "passed", new DateOnly(2026, 12, 10), "lars", null, null));
    }

    [Fact]
    public async Task ListTests_NewestFirstAndTenantScoped()
    {
        // Arrange
        var harness = new Harness();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        await harness.Tests.RecordTestAsync(
            "financialservices", "backup-restore", "passed", new DateOnly(2026, 12, 1), "lars", null, tenantA);
        await harness.Tests.RecordTestAsync(
            "financialservices", "failover-drill", "failed", new DateOnly(2026, 12, 10), "lars", null, tenantA);
        await harness.Tests.RecordTestAsync(
            "insurance", "backup-restore", "passed", new DateOnly(2026, 12, 5), "lars", null, tenantB);

        // Act
        var tenantATests = await harness.Tests.ListTestsAsync(tenantA);
        var allTests = await harness.Tests.ListTestsAsync(null);
        var tenantBTests = await harness.Tests.ListTestsAsync(tenantB);

        // Assert
        Assert.Equal(2, tenantATests.Count);
        Assert.Equal("failover-drill", tenantATests[0].ScenarioName);
        Assert.Equal("backup-restore", tenantATests[1].ScenarioName);
        Assert.Equal(3, allTests.Count);
        var tenantBTest = Assert.Single(tenantBTests);
        Assert.Equal("insurance", tenantBTest.Module);
    }

    // The DORA register demo (M20 exit criterion).

    [Fact]
    public async Task DoraRegister_Demo_AssemblesThePackFromTheRealServices()
    {
        // Arrange: the full DORA state through the real services: one
        // contract, one ICT service linked to it, one risk entry, one
        // DORA-classified incident, one NIS2-only incident and one
        // resilience test.
        var harness = new Harness();
        var contract = await harness.ContractAsync();
        await harness.Ict.AddServiceAsync(
            "NorthCloud", "Primary hosting", "critical", contract.Id,
            "{\"exitStrategy\":true}", null);
        await harness.Risks.AddRiskEntryAsync(
            "financialservices", "R1", "Payment service outage", "implemented", null);
        var doraIncident = await harness.Incidents.RegisterIncidentAsync(
            "financialservices", "Payment API outage", "major", new DateOnly(2026, 12, 15),
            "settlements delayed", null, "major-ict-incident", "lars");
        await harness.Incidents.RegisterIncidentAsync(
            "manufacturing", "Order API outage", "major", new DateOnly(2026, 12, 15),
            null, null, null, "lars");
        await harness.Tests.RecordTestAsync(
            "financialservices", "backup-restore", "passed", new DateOnly(2026, 12, 10), "lars", null, null);

        // Act: generate the DORA register.
        var register = await harness.Dora.GenerateAsync(null);

        // Assert: the ICT risk register maps from the module risk
        // entries, the ICT service carries its contract link, only the
        // DORA-classified incident appears as an ICT incident, the
        // pending initial notification is the one overdue DORA step,
        // and the resilience test is in the bundle.
        var riskEntry = Assert.Single(register.IctRiskRegister);
        Assert.Equal("R1", riskEntry.RiskCode);
        Assert.Equal("financialservices", riskEntry.Module);

        var ictService = Assert.Single(register.IctServices);
        Assert.Equal("NorthCloud", ictService.Provider);
        Assert.Equal(contract.Id, ictService.ContractRef);

        var ictIncident = Assert.Single(register.IctIncidents);
        Assert.Equal(doraIncident.Id, ictIncident.Id);
        Assert.Equal("major-ict-incident", ictIncident.DoraClassification);

        var overdue = Assert.Single(register.OverdueNotifications);
        Assert.Equal("dora-initial-notification", overdue.DueStep);
        Assert.Equal(doraIncident.Id, overdue.Incident.Id);
        Assert.Equal(new DateOnly(2026, 12, 16), overdue.DueOn);

        var resilienceTest = Assert.Single(register.ResilienceTests);
        Assert.Equal("backup-restore", resilienceTest.ScenarioName);
        Assert.Equal("passed", resilienceTest.Outcome);
    }

    [Fact]
    public async Task DoraRegister_TenantScoped_ContainsOnlyThatTenant()
    {
        // Arrange
        var harness = new Harness();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        await harness.Incidents.RegisterIncidentAsync(
            "financialservices", "Payment API outage", "major", new DateOnly(2026, 12, 15),
            null, tenantA, "major-ict-incident", "lars");
        await harness.Tests.RecordTestAsync(
            "financialservices", "backup-restore", "passed", new DateOnly(2026, 12, 10), "lars", null, tenantA);
        await harness.Tests.RecordTestAsync(
            "insurance", "backup-restore", "partial", new DateOnly(2026, 12, 11), "lars", null, tenantB);

        // Act
        var registerA = await harness.Dora.GenerateAsync(tenantA);
        var registerB = await harness.Dora.GenerateAsync(tenantB);

        // Assert
        Assert.Equal(tenantA, registerA.TenantId);
        var ictIncident = Assert.Single(registerA.IctIncidents);
        Assert.Equal(tenantA, ictIncident.TenantId);
        var resilienceTest = Assert.Single(registerA.ResilienceTests);
        Assert.Equal("financialservices", resilienceTest.Module);

        var tenantBTest = Assert.Single(registerB.ResilienceTests);
        Assert.Equal("insurance", tenantBTest.Module);
        Assert.Empty(registerB.IctIncidents);
    }
}
