using ERP.Host.Data;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The host DORA register service (TDS v3.0 section 10.3, milestone
/// M20 part 3): assembles the DORA pack deep into one export bundle:
/// the ICT risk register mapped from the module risk entries, the
/// register of ICT services, the DORA-classified incidents with
/// their pending initial notifications and the resilience-testing
/// records. Every section is read live through the M18 register
/// services and the part 3 resilience service, so the export and the
/// API surfaces can never drift apart; the register is never
/// persisted, so an export always shows the current state.
/// </summary>
public class DoraRegisterService : IDoraRegisterService
{
    private const string DoraNotificationStep = "dora-initial-notification";

    private readonly IIncidentService _incidents;
    private readonly IRiskRegisterService _risks;
    private readonly IIctRegisterService _ict;
    private readonly IResilienceTestService _tests;
    private readonly ILogger<DoraRegisterService> _logger;

    public DoraRegisterService(
        IIncidentService incidents,
        IRiskRegisterService risks,
        IIctRegisterService ict,
        IResilienceTestService tests,
        ILogger<DoraRegisterService> logger)
    {
        _incidents = incidents ?? throw new ArgumentNullException(nameof(incidents));
        _risks = risks ?? throw new ArgumentNullException(nameof(risks));
        _ict = ict ?? throw new ArgumentNullException(nameof(ict));
        _tests = tests ?? throw new ArgumentNullException(nameof(tests));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<DoraRegister> GenerateAsync(
        Guid? tenantId = null, CancellationToken cancellationToken = default)
    {
        // The registers through their services, so the export and the
        // API surfaces can never drift apart. The ICT risk register is
        // mapped from the module risk entries (section 10.3 design
        // note), the ICT incidents are the DORA-classified subset of
        // the shared incident register.
        var riskEntries = await _risks.ListRiskEntriesAsync(tenantId, cancellationToken);
        var ictServices = await _ict.ListServicesAsync(tenantId, cancellationToken);
        var incidents = await _incidents.ListIncidentsAsync(tenantId, cancellationToken);
        var ictIncidents = incidents
            .Where(incident => incident.DoraClassification is not null)
            .ToList();

        // The pending DORA initial notifications past their due day on
        // the generation day; the NIS2 steps stay out of the DORA
        // register.
        var generatedOn = DateOnly.FromDateTime(DateTime.UtcNow);
        var overdueSteps = await _incidents.ListOverdueAsync(generatedOn, tenantId, cancellationToken);
        var overdueNotifications = overdueSteps
            .Where(step => step.DueStep == DoraNotificationStep)
            .ToList();

        var resilienceTests = await _tests.ListTestsAsync(tenantId, cancellationToken);

        _logger.LogInformation(
            "DORA register: generated for tenant {TenantId} ({RiskEntries} risk entries, {IctServices} ICT services, {IctIncidents} ICT incidents, {ResilienceTests} resilience tests)",
            tenantId?.ToString() ?? "host", riskEntries.Count, ictServices.Count, ictIncidents.Count, resilienceTests.Count);

        return new DoraRegister(
            tenantId,
            DateTimeOffset.UtcNow,
            generatedOn,
            riskEntries,
            ictServices,
            ictIncidents,
            overdueNotifications,
            resilienceTests);
    }
}
