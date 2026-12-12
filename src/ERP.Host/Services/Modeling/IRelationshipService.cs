using System.Text.Json.Nodes;
using ERP.Host.Data;
using ERP.ModelingPrimitives;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// The host relationship service (TDS v3.0 section 6.3, milestone M16):
/// persists the relationship type registry and the temporal party
/// relationships, delegating the rules to the
/// ERP.ModelingPrimitives relationships engine (self-relationship and
/// period checks, the inclusive-bounds overlap rule, the cardinality
/// maximum from the type registry).
/// </summary>
public interface IRelationshipService
{
    /// <summary>
    /// Registers (or replaces) a relationship type in the party
    /// relationship type registry.
    /// </summary>
    /// <param name="code">The type code, e.g. "parent-of".</param>
    /// <param name="inverseCode">The inverse type code; null means symmetric.</param>
    /// <param name="maxCardinality">The per-party maximum; null means unlimited.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The persisted type row.</returns>
    Task<PartyRelationshipType> RegisterTypeAsync(
        string code,
        string? inverseCode = null,
        int? maxCardinality = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a temporal relationship after the engine rules pass: legal
    /// parties, a legal period, no overlap with an existing relationship
    /// of the type between the same pair (the in-process mirror of the
    /// storage exclusion constraint), and the cardinality maximum.
    /// </summary>
    /// <param name="relationship">The candidate relationship.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The persisted relationship row.</returns>
    /// <exception cref="KeyNotFoundException">When the type is not registered.</exception>
    /// <exception cref="InvalidOperationException">When a rule refuses the add, with the reason.</exception>
    Task<PartyRelationship> AddRelationshipAsync(
        Relationship relationship,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the relationships in effect on the given day where the party
    /// is on either side.
    /// </summary>
    /// <param name="partyRef">The party.</param>
    /// <param name="on">The day to test.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The effective relationship rows.</returns>
    Task<IReadOnlyList<PartyRelationship>> ListEffectiveAsync(
        Guid partyRef,
        DateOnly on,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The inverse type code of a registered type (the registry value, or
    /// the code itself for symmetric types).
    /// </summary>
    /// <param name="typeCode">The type code.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The inverse type code.</returns>
    /// <exception cref="KeyNotFoundException">When the type is not registered.</exception>
    Task<string> GetInverseAsync(string typeCode, CancellationToken cancellationToken = default);
}
