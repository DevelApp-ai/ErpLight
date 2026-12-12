using System.Text.Json.Nodes;
using ERP.ModelingPrimitives;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// A named status guard evaluator (TDS v3.0 section 6.5, milestone M16):
/// transitions declare guards by name and the host resolves the names to
/// evaluators from DI. A guard with no registered evaluator fails closed.
/// </summary>
public interface IStatusGuard
{
    /// <summary>The guard name the transition tables reference.</summary>
    string Name { get; }

    /// <summary>
    /// Evaluates the guard against the entity instance the transition
    /// applies to; null when the transition is unconditional data-wise.
    /// </summary>
    /// <param name="instance">The entity instance.</param>
    /// <returns>The guard result with the refusal reason when unsatisfied.</returns>
    StatusGuardResult Evaluate(JsonObject? instance);
}

/// <summary>
/// The transition preview served to the UI and the write path: the
/// decision, the legal targets of the source status, and the outbox
/// effect keys the transition would emit.
/// </summary>
/// <param name="Decision">The evaluated decision.</param>
/// <param name="LegalTargets">The legal target statuses of the source status.</param>
/// <param name="EffectKeys">The side-effect event keys the transition declares.</param>
public sealed record StatusPreview(
    StatusDecision Decision,
    IReadOnlyList<string> LegalTargets,
    IReadOnlyList<string> EffectKeys);

/// <summary>
/// The host status service (TDS v3.0 section 6.5, milestone M16): the
/// registered transition tables per (module, entity) are persisted in
/// status.transition, and every evaluation delegates to the
/// ERP.ModelingPrimitives status machine: illegal transitions are
/// refused with the legal target list, named guards fail closed, and
/// the declared side effects are emitted as outbox events when a
/// transition is applied. The document write itself stays with the
/// owning plugin; its write path calls this service so the UI preview
/// and the write check can never drift apart.
/// </summary>
public interface IStatusService
{
    /// <summary>
    /// Registers (or replaces) the transition table of one (module,
    /// entity) status machine.
    /// </summary>
    /// <param name="module">The owning plugin module id.</param>
    /// <param name="entity">The entity whose statuses the machine governs.</param>
    /// <param name="transitions">The transition table; the machine rules are validated before the save.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task RegisterTransitionsAsync(
        string module,
        string entity,
        IReadOnlyList<StatusTransition> transitions,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The legal target statuses of a source status, for UI status
    /// pickers.
    /// </summary>
    /// <param name="module">The owning plugin module id.</param>
    /// <param name="entity">The entity.</param>
    /// <param name="from">The source status.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The legal target statuses.</returns>
    /// <exception cref="KeyNotFoundException">When no machine is registered for the (module, entity).</exception>
    Task<IReadOnlyList<string>> GetLegalTargetsAsync(
        string module, string entity, string from, CancellationToken cancellationToken = default);

    /// <summary>
    /// Pre-checks a transition the way the write path will: the decision
    /// with the evaluated guard, the legal targets and the effect keys
    /// the transition would emit. Refusals are data, not errors, so the
    /// preview always succeeds when the machine exists.
    /// </summary>
    /// <param name="module">The owning plugin module id.</param>
    /// <param name="entity">The entity.</param>
    /// <param name="from">The source status.</param>
    /// <param name="to">The candidate target status.</param>
    /// <param name="instance">The entity instance the guards evaluate.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The preview.</returns>
    /// <exception cref="KeyNotFoundException">When no machine is registered for the (module, entity).</exception>
    Task<StatusPreview> PreviewAsync(
        string module,
        string entity,
        string from,
        string to,
        JsonObject? instance = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies a transition on the write path: evaluates the machine and
    /// its guards, and when allowed emits one outbox event per declared
    /// side-effect key. A refused transition throws and emits nothing.
    /// </summary>
    /// <param name="module">The owning plugin module id.</param>
    /// <param name="entity">The entity.</param>
    /// <param name="recordId">The transitioning record (a logical cross-schema reference).</param>
    /// <param name="from">The source status.</param>
    /// <param name="to">The target status.</param>
    /// <param name="instance">The entity instance the guards evaluate.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The applied transition's preview.</returns>
    /// <exception cref="KeyNotFoundException">When no machine is registered for the (module, entity).</exception>
    /// <exception cref="InvalidOperationException">When the machine or its guards refuse the transition, with the reason.</exception>
    Task<StatusPreview> ApplyTransitionAsync(
        string module,
        string entity,
        Guid recordId,
        string from,
        string to,
        JsonObject? instance = null,
        CancellationToken cancellationToken = default);
}
