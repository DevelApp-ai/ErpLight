using ERP.Compliance;
using ERP.Host.Data;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The GDPR erasure surface (TDS v3.0 section 10.1, milestone M18):
/// the erasure drill over the M16 party surfaces, the legal holds that
/// block it, and the request records that document every executed
/// drill.
/// </summary>
public interface IErasureService
{
    /// <summary>
    /// Executes the erasure drill for one data subject: builds the
    /// plan from the subject's party rows (contact mechanisms are
    /// anonymized, relationship attribute payloads are tombstoned),
    /// respects the legal holds, records the request and the audit
    /// trail, and publishes SubjectErasedEvent so the secondary stores
    /// purge their copies. A subject with no personal data rows
    /// completes with an empty plan: nothing to erase is a valid
    /// outcome.
    /// </summary>
    /// <exception cref="ArgumentException">The requester is blank.</exception>
    /// <exception cref="InvalidOperationException">The plan names a party surface the drill cannot execute.</exception>
    Task<ErasureResult> ExecuteErasureAsync(
        Guid partyRef,
        Guid? tenantId,
        string requestedBy,
        string? reason = null,
        CancellationToken cancellationToken = default);

    /// <summary>Gets one erasure request record.</summary>
    /// <exception cref="KeyNotFoundException">The request is unknown.</exception>
    Task<ErasureRequestRow> GetRequestAsync(Guid requestId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the erasure request records newest first; a tenant id
    /// lists only that tenant's requests.
    /// </summary>
    Task<IReadOnlyList<ErasureRequestRow>> ListRequestsAsync(
        Guid? tenantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a legal hold that blocks erasure for one entity. A
    /// tenant-scoped hold only blocks that tenant's erasures; a hold
    /// without a tenant blocks every tenant's.
    /// </summary>
    /// <exception cref="ArgumentException">Module, entity or reason is blank.</exception>
    /// <exception cref="InvalidOperationException">A hold already exists for the scope.</exception>
    Task<LegalHoldRow> AddLegalHoldAsync(
        string module,
        string entity,
        Guid? tenantId,
        string reason,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the legal holds. A tenant id lists that tenant's holds
    /// plus the tenant-agnostic ones; null lists every hold.
    /// </summary>
    Task<IReadOnlyList<LegalHoldRow>> ListLegalHoldsAsync(
        Guid? tenantId,
        CancellationToken cancellationToken = default);
}

/// <summary>The executed erasure drill: the persisted request record and the plan it executed.</summary>
/// <param name="Request">The erasure request row persisted with the plan and the step counts.</param>
/// <param name="Plan">The erasure plan as executed.</param>
public sealed record ErasureResult(ErasureRequestRow Request, ErasurePlan Plan);
