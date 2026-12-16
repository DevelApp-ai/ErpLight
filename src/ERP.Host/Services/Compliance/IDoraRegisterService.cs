using ERP.Host.Data;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The DORA register export surface (TDS v3.0 section 10.3, milestone
/// M20 part 3): one bundle that assembles the DORA pack deep for a
/// regulator or an auditor: the ICT risk register (mapped from the
/// module risk entries), the register of ICT services, the
/// DORA-classified incidents with their pending initial
/// notifications and the resilience-testing records. The register is
/// generated on demand from the live state, never persisted, and
/// serialized as one JSON document.
/// </summary>
public interface IDoraRegisterService
{
    /// <summary>
    /// Generates the DORA register. A tenant id scopes every section
    /// to that tenant; null exports the host-level state.
    /// </summary>
    Task<DoraRegister> GenerateAsync(Guid? tenantId = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// The DORA register document (TDS v3.0 section 10.3, milestone M20
/// part 3): one export bundle with every section of the DORA pack
/// deep.
/// </summary>
/// <param name="TenantId">The tenant the register is scoped to, or null for host level.</param>
/// <param name="GeneratedAt">UTC time the register was generated.</param>
/// <param name="GeneratedOn">The day the register was generated; the overdue notifications are evaluated on this day.</param>
/// <param name="IctRiskRegister">The module risk register entries the ICT risk register is mapped from.</param>
/// <param name="IctServices">The register of ICT services (third-party providers with contract clause tracking).</param>
/// <param name="IctIncidents">The DORA-classified incidents from the shared incident register.</param>
/// <param name="OverdueNotifications">The pending DORA initial notifications past their due day on the generation day.</param>
/// <param name="ResilienceTests">The resilience-testing records, newest first.</param>
public sealed record DoraRegister(
    Guid? TenantId,
    DateTimeOffset GeneratedAt,
    DateOnly GeneratedOn,
    IReadOnlyList<RiskEntryRow> IctRiskRegister,
    IReadOnlyList<IctServiceRow> IctServices,
    IReadOnlyList<IncidentRow> IctIncidents,
    IReadOnlyList<IncidentOverdue> OverdueNotifications,
    IReadOnlyList<ResilienceTestRow> ResilienceTests);
