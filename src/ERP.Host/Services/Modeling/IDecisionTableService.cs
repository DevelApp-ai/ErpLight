using System.Text.Json.Nodes;
using ERP.ModelingPrimitives;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// The host decision-table service (TDS v3.0 section 6.7, milestone M17):
/// tier T2 decision tables are registry data, versioned per tenant in
/// rules.decision_table, and the host resolves the effective table with
/// the tenant overlay: a published tenant version wins over the shared
/// base, and the highest published version wins within a scope.
/// Evaluations delegate to the ERP.ModelingPrimitives evaluator, so the
/// write-path checks and the why-panel trace can never drift apart.
/// </summary>
public interface IDecisionTableService
{
    /// <summary>
    /// Registers (or replaces) one version of a decision table. The table
    /// is validated as registry data first; a malformed table is refused
    /// with every issue joined, and nothing is persisted.
    /// </summary>
    /// <param name="table">The decision table version to register.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="InvalidOperationException">When the table is malformed, with the joined issues.</exception>
    Task RegisterAsync(DecisionTable table, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves the effective table for a code: the highest published
    /// tenant version wins over the highest published shared base
    /// version.
    /// </summary>
    /// <param name="code">The table code.</param>
    /// <param name="tenantId">The tenant scope; null reads the shared base table only.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The effective table.</returns>
    /// <exception cref="KeyNotFoundException">When no published version is registered for the code in scope.</exception>
    Task<DecisionTable> GetEffectiveAsync(
        string code,
        Guid? tenantId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Evaluates an entity instance against the effective table of a
    /// code, with the why-panel trace the frontend renders.
    /// </summary>
    /// <param name="code">The table code.</param>
    /// <param name="instance">The entity instance to decide over; null means all inputs blank.</param>
    /// <param name="tenantId">The tenant scope; null reads the shared base table only.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The decision result with the why-panel trace.</returns>
    /// <exception cref="KeyNotFoundException">When no published version is registered for the code in scope.</exception>
    Task<DecisionResult> EvaluateAsync(
        string code,
        JsonObject? instance,
        Guid? tenantId = null,
        CancellationToken cancellationToken = default);
}
