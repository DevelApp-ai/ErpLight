using System.Text.Json.Nodes;
using ERP.Compliance;
using ERP.Host.Data;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The GDPR surface (TDS v3.0 section 10.1, milestone M18): the data map
/// generated from the registered effective schemas, and the erasure drill
/// that plans and executes a subject's erasure over the M16 party
/// surfaces, honoring legal holds and reaching the secondary stores
/// through the SubjectErasedEvent.
/// </summary>
public interface IGdprService
{
    /// <summary>
    /// Builds the tenant's data map: which fields in which modules hold
    /// which categories of personal data, derived from the active core
    /// schemas composed with their overlays. Conflicted compositions are
    /// refused for validation and skipped here; the effective-schema
    /// inspector owns their conflict report.
    /// </summary>
    Task<DataMapDocument> BuildDataMapAsync(
        Guid? tenantId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the erasure records of a tenant scope, newest first.
    /// </summary>
    Task<IReadOnlyList<ErasureRecord>> ListErasureRecordsAsync(
        Guid? tenantId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs one erasure drill for a data subject: builds the plan from
    /// the data map and the active legal holds, executes the contact
    /// anonymization and reference tombstoning on the party surfaces,
    /// appends the audit trail, emits SubjectErasedEvent for the
    /// secondary stores, and stores the erasure record.
    /// </summary>
    /// <exception cref="InvalidOperationException">The subject reference is blank.</exception>
    Task<ErasureDrillResult> RunErasureDrillAsync(
        Guid subjectRef,
        Guid? tenantId = null,
        string actor = "gdpr-drill",
        CancellationToken cancellationToken = default);
}

/// <summary>
/// The outcome of one erasure drill: the stored record and the executed
/// plan, plus the per-entity result document (executed with affected
/// counts, retained under legal holds, or deferred when no executor is
/// registered for the entity).
/// </summary>
/// <param name="Record">The stored compliance.erasure_record row.</param>
/// <param name="Plan">The plan the drill executed.</param>
/// <param name="Result">The per-entity result document.</param>
public sealed record ErasureDrillResult(
    ErasureRecord Record,
    ErasurePlan Plan,
    JsonObject Result);
