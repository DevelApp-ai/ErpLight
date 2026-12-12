using ERP.Host.Data;
using ERP.ModelingPrimitives;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// The host data ownership service (TDS v3.0 section 6.8, milestone M16):
/// persists the owner and derivation registries, delegates the rules to
/// the ERP.ModelingPrimitives ownership engine (read-only derived
/// fields, correction-at-source), and plans the propagation of changed
/// source fields as outbox events. Consumers apply the copies keyed on
/// the outbox event id, so a redelivered plan is a no-op.
/// </summary>
public interface IDataOwnershipService
{
    /// <summary>
    /// Registers (or replaces) a data owner in the owner registry.
    /// </summary>
    /// <param name="owner">The owner registry entry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The persisted owner row.</returns>
    Task<OwnershipOwnerEntry> RegisterOwnerAsync(
        DataOwner owner, CancellationToken cancellationToken = default);

    /// <summary>
    /// Registers a derivation: one source-of-truth field and its derived
    /// copies.
    /// </summary>
    /// <param name="derivation">The derivation registry entry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The persisted derivation row.</returns>
    Task<OwnershipDerivationEntry> RegisterDerivationAsync(
        Derivation derivation, CancellationToken cancellationToken = default);

    /// <summary>
    /// The write-path rule: refuses writes to registered derived fields
    /// with the owning field, so the UI can link to the source ("correct
    /// it at the source").
    /// </summary>
    /// <param name="fieldPath">The field being written.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The decision with the owning field, or the allowed decision.</returns>
    Task<OwnershipDecision> ValidateWriteAsync(
        string fieldPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Guard rule: an x-erplight.derived-from value must reference a
    /// registered source.
    /// </summary>
    /// <param name="derivedFrom">The referenced source path.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The decision, refusing unregistered sources.</returns>
    Task<OwnershipDecision> ValidateDerivedFromAsync(
        string derivedFrom, CancellationToken cancellationToken = default);

    /// <summary>
    /// Plans the propagation when a source-of-truth field changes and
    /// emits one FieldPropagationPlannedEvent per target through the
    /// outbox.
    /// </summary>
    /// <param name="sourcePath">The changed owning field.</param>
    /// <param name="sourceValue">The source's new value; null means cleared.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The propagation targets, registry order; empty when nothing is registered for the source.</returns>
    Task<IReadOnlyList<PropagationTarget>> PropagateAsync(
        string sourcePath, string? sourceValue, CancellationToken cancellationToken = default);

    /// <summary>
    /// The stale-fields view: the registered copies whose current value
    /// no longer matches the source value (mismatch or unreported), the
    /// staleness indicator behind the data-quality view.
    /// </summary>
    /// <param name="sourcePath">The owning field.</param>
    /// <param name="sourceValue">The source's current value.</param>
    /// <param name="copies">The derived copies' current values.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stale target paths, registry order.</returns>
    Task<IReadOnlyList<string>> FindStaleCopiesAsync(
        string sourcePath,
        string? sourceValue,
        IReadOnlyList<DerivedCopy> copies,
        CancellationToken cancellationToken = default);
}
