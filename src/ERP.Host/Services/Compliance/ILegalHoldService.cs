using ERP.Host.Data;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The legal hold surface (TDS v3.0 section 10.1, milestone M18): holds
/// block erasure drills per (module, entity); a released hold lets later
/// drills erase again.
/// </summary>
public interface ILegalHoldService
{
    /// <summary>
    /// Places a hold on one (module, entity) surface.
    /// </summary>
    /// <exception cref="InvalidOperationException">A hold is already active on the surface.</exception>
    Task<LegalHold> AddAsync(
        string module,
        string entity,
        string reason,
        Guid? tenantId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Releases a hold; the row stays for the audit trail.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No hold with the id exists.</exception>
    /// <exception cref="InvalidOperationException">The hold is already released.</exception>
    Task ReleaseAsync(Guid holdId, CancellationToken cancellationToken = default);

    /// <summary>Lists the active holds of a tenant scope, placed oldest first.</summary>
    Task<IReadOnlyList<LegalHold>> ListActiveAsync(
        Guid? tenantId = null,
        CancellationToken cancellationToken = default);
}
