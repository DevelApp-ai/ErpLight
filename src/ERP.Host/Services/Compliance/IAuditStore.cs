using System.Text.Json.Nodes;
using ERP.Host.Data;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The tenant-scoped audit store (TDS v3.0 sections 10.1-10.4, milestone
/// M18): every compliance-relevant fact lands here with its retention
/// class, so the store itself obeys the retention policy tables and the
/// regulation exports (part 4) can cite it as evidence.
/// </summary>
public interface IAuditStore
{
    /// <summary>
    /// Appends one audit fact. The occurred time is now; the payload is
    /// optional detail stored as jsonb.
    /// </summary>
    Task<AuditEntry> AppendAsync(
        Guid? tenantId,
        string actor,
        string action,
        string entityType,
        string entityId,
        JsonObject? payload = null,
        string? retentionClass = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Queries the audit trail, oldest first. Every filter is optional;
    /// the tenant scope matches the stored scope exactly, so a shared
    /// (null-tenant) query sees shared facts only.
    /// </summary>
    Task<IReadOnlyList<AuditEntry>> QueryAsync(
        Guid? tenantId = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        string? entityType = null,
        CancellationToken cancellationToken = default);
}
