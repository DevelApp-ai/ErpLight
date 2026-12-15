using ERP.Host.Data;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The risk register surface (TDS v3.0 section 10.2, milestone M18):
/// the module-level risk register entries with their control status
/// (the NIS2 Article 21(2)(a) measure) and the per-module control
/// self-assessments (the NIS2 Article 21(2)(f) effectiveness measure).
/// </summary>
public interface IRiskRegisterService
{
    /// <summary>
    /// Adds a risk register entry for one module; the (module, risk
    /// code) pair is unique per tenant.
    /// </summary>
    /// <exception cref="ArgumentException">Module, risk code or description is blank.</exception>
    /// <exception cref="InvalidOperationException">The (module, risk code) pair is already registered for the tenant.</exception>
    Task<RiskEntryRow> AddRiskEntryAsync(
        string module,
        string riskCode,
        string description,
        string controlStatus,
        Guid? tenantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the risk register entries; a tenant id lists only that
    /// tenant's entries.
    /// </summary>
    Task<IReadOnlyList<RiskEntryRow>> ListRiskEntriesAsync(
        Guid? tenantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records one control self-assessment with its evidence payload.
    /// </summary>
    /// <exception cref="ArgumentException">Module, control name, status, assessor or date is invalid.</exception>
    Task<ControlAssessmentRow> AssessControlAsync(
        string module,
        string controlName,
        string status,
        DateOnly assessedOn,
        string assessedBy,
        string? evidenceJson,
        Guid? tenantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the control self-assessments newest first; a tenant id
    /// lists only that tenant's assessments.
    /// </summary>
    Task<IReadOnlyList<ControlAssessmentRow>> ListAssessmentsAsync(
        Guid? tenantId, CancellationToken cancellationToken = default);
}
