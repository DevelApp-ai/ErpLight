using ERP.Compliance;
using ERP.Host.Data;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The compliance pack export surface (TDS v3.0 section 10.5, milestone
/// M18 part 4): one bundle that assembles the whole compliance state
/// for a regulator or an auditor: the GDPR data map, the retention
/// policy table, the legal holds, the erasure evidence records, the
/// NIS2/DORA registers (incidents, risks, controls, ICT services), the
/// AI register and the audit summary. The pack is generated on demand
/// from the live state, never persisted, and serialized as one JSON
/// document.
/// </summary>
public interface ICompliancePackService
{
    /// <summary>
    /// Generates the compliance pack. A tenant id scopes every section
    /// to that tenant; null exports the host-level state.
    /// </summary>
    Task<CompliancePack> GenerateAsync(Guid? tenantId = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// The compliance pack document (TDS v3.0 section 10.5, milestone
/// M18): one export bundle with every compliance section.
/// </summary>
/// <param name="TenantId">The tenant the pack is scoped to, or null for host level.</param>
/// <param name="GeneratedAt">UTC time the pack was generated.</param>
/// <param name="GeneratedOn">The day the pack was generated; the overdue steps are evaluated on this day.</param>
/// <param name="DataMap">The GDPR data map generated from the schema registry.</param>
/// <param name="RetentionPolicies">The retention policy table.</param>
/// <param name="LegalHolds">The legal holds in scope.</param>
/// <param name="ErasureRequests">The erasure evidence records, newest first.</param>
/// <param name="Incidents">The NIS2/DORA incident register rows.</param>
/// <param name="OverdueSteps">The overdue reporting steps evaluated on the generation day.</param>
/// <param name="RiskEntries">The module risk register rows.</param>
/// <param name="ControlAssessments">The control self-assessments, newest first.</param>
/// <param name="IctServices">The DORA register of information rows.</param>
/// <param name="AiCapabilities">The AI register rows.</param>
/// <param name="AuditSummary">The audit store summary: entry count, per-action counts and the recent trail.</param>
public sealed record CompliancePack(
    Guid? TenantId,
    DateTimeOffset GeneratedAt,
    DateOnly GeneratedOn,
    DataMapDocument DataMap,
    IReadOnlyList<RetentionPolicyRow> RetentionPolicies,
    IReadOnlyList<LegalHoldRow> LegalHolds,
    IReadOnlyList<ErasureRequestRow> ErasureRequests,
    IReadOnlyList<IncidentRow> Incidents,
    IReadOnlyList<IncidentOverdue> OverdueSteps,
    IReadOnlyList<RiskEntryRow> RiskEntries,
    IReadOnlyList<ControlAssessmentRow> ControlAssessments,
    IReadOnlyList<IctServiceRow> IctServices,
    IReadOnlyList<AiRegisterRow> AiCapabilities,
    CompliancePackAuditSummary AuditSummary);

/// <summary>
/// The audit summary of one compliance pack: the total entry count, the
/// per-action counts and the most recent entries as the trail.
/// </summary>
/// <param name="TotalEntries">How many audit entries are in scope.</param>
/// <param name="ActionCounts">The entry counts per action code, most frequent first.</param>
/// <param name="RecentEntries">The most recent audit entries, newest first.</param>
public sealed record CompliancePackAuditSummary(
    int TotalEntries,
    IReadOnlyList<CompliancePackActionCount> ActionCounts,
    IReadOnlyList<AuditEntryRow> RecentEntries);

/// <summary>One action code with its audit entry count.</summary>
/// <param name="Action">The action code, e.g. "subject-erased".</param>
/// <param name="Count">How many entries carry the action.</param>
public sealed record CompliancePackActionCount(string Action, int Count);
