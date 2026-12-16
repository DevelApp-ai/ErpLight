using ERP.Host.Data;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The resilience-testing records surface (TDS v3.0 section 10.3,
/// milestone M20 part 3): the DORA resilience-testing programme
/// evidence. Every recorded test lands in the audit store through
/// the M18 audit surface.
/// </summary>
public interface IResilienceTestService
{
    /// <summary>
    /// Records one resilience-testing result.
    /// </summary>
    /// <exception cref="ArgumentException">Module, scenario, outcome or tester is blank, or the outcome is unknown.</exception>
    Task<ResilienceTestRow> RecordTestAsync(
        string module,
        string scenarioName,
        string outcome,
        DateOnly testedOn,
        string testedBy,
        string? findingsJson,
        Guid? tenantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the resilience-testing records newest first; a tenant id
    /// lists only that tenant's records.
    /// </summary>
    Task<IReadOnlyList<ResilienceTestRow>> ListTestsAsync(
        Guid? tenantId, CancellationToken cancellationToken = default);
}
