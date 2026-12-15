using ERP.Host.Data;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The tenant-scoped audit store surface (TDS v3.0 sections 10.1 and
/// 10.4, milestone M18): every compliance action lands with actor,
/// action, entity, payload and retention class. The erasure drill
/// writes its trail through the compliance context in the same save;
/// this surface serves the other compliance writers (the part 3
/// registers) and the part 4 export.
/// </summary>
public interface IAuditService
{
    /// <summary>
    /// Records one audit entry and persists it immediately.
    /// </summary>
    /// <exception cref="ArgumentException">Actor, action, module or entity is blank.</exception>
    Task<AuditEntryRow> RecordAsync(
        string actor,
        string action,
        string module,
        string entity,
        Guid? recordId,
        string? payloadJson,
        Guid? tenantId,
        string? retentionClass,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists audit entries newest first. A tenant id lists only that
    /// tenant's entries; null lists every entry. An optional module
    /// filter narrows to one module.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The limit is not positive.</exception>
    Task<IReadOnlyList<AuditEntryRow>> ListAsync(
        Guid? tenantId,
        string? module,
        int limit,
        CancellationToken cancellationToken = default);
}
