using System.Text.Json.Nodes;

namespace ERP.ModelingPrimitives;

/// <summary>
/// A registered status transition (TDS v3.0 section 6.5). The transition
/// table is registry data: the schema constrains legal status values, the
/// table constrains legal changes. The guard is a named rule the caller
/// evaluates against the entity instance (fail-closed when no evaluator is
/// registered); the side effects are outbox event keys emitted when the
/// transition happens.
/// </summary>
/// <param name="From">The source status.</param>
/// <param name="To">The target status.</param>
/// <param name="Guard">The named guard rule; null means unconditional.</param>
/// <param name="SideEffects">Outbox event keys emitted on the transition; null means none.</param>
public sealed record StatusTransition(
    string From,
    string To,
    string? Guard = null,
    IReadOnlyList<string>? SideEffects = null)
{
    /// <summary>The side-effect event keys, empty when none were declared.</summary>
    public IReadOnlyList<string> EffectKeys => SideEffects ?? Array.Empty<string>();
}

/// <summary>The outcome of a named guard rule evaluated against an entity instance.</summary>
/// <param name="Satisfied">True when the guard passes.</param>
/// <param name="Reason">Human-readable explanation when unsatisfied; null otherwise.</param>
public sealed record StatusGuardResult(bool Satisfied, string? Reason = null)
{
    /// <summary>A passing guard result.</summary>
    /// <returns>The satisfied result.</returns>
    public static StatusGuardResult Pass() => new(true);

    /// <summary>A failing guard result carrying the explanation.</summary>
    /// <param name="reason">Why the guard is unsatisfied, e.g. "the order has no carrier set".</param>
    /// <returns>The unsatisfied result.</returns>
    public static StatusGuardResult Fail(string reason) => new(false, reason);
}

/// <summary>The outcome of a transition evaluation.</summary>
/// <param name="Allowed">True when the transition is legal and its guard (if any) is satisfied.</param>
/// <param name="Guard">The guard that was evaluated, when the transition declares one.</param>
/// <param name="Reason">Human-readable refusal reason; null when allowed.</param>
public sealed record StatusDecision(bool Allowed, string? Guard = null, string? Reason = null);

/// <summary>
/// A lifecycle status state machine (TDS v3.0 section 6.5) backed by a
/// registered transition table. The machine is the single authority for
/// legal transitions: the UI pre-checks with Evaluate so illegal changes
/// are prevented client-side, and the write path calls the same Evaluate
/// before saving, so the two can never drift apart. Side effects are
/// returned as event keys so the host emits them through the outbox.
/// </summary>
public sealed class StatusMachine
{
    private readonly Dictionary<string, List<StatusTransition>> transitionsByFrom =
        new(StringComparer.Ordinal);

    /// <summary>
    /// Builds a machine from the registered transition table. Duplicate
    /// (from, to) pairs and empty statuses are refused: the table is
    /// registry data and malformed rows must not silently win.
    /// </summary>
    /// <param name="transitions">The registered transitions.</param>
    public StatusMachine(IEnumerable<StatusTransition> transitions)
    {
        ArgumentNullException.ThrowIfNull(transitions);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var transition in transitions)
        {
            if (string.IsNullOrWhiteSpace(transition.From) || string.IsNullOrWhiteSpace(transition.To))
            {
                throw new ArgumentException(
                    $"transition statuses must be non-empty (got '{transition.From}' -> '{transition.To}')");
            }

            if (!seen.Add(transition.From + "->" + transition.To))
            {
                throw new ArgumentException($"duplicate transition {transition.From} -> {transition.To}");
            }

            if (!transitionsByFrom.TryGetValue(transition.From, out var list))
            {
                list = new List<StatusTransition>();
                transitionsByFrom[transition.From] = list;
            }

            list.Add(transition);
        }
    }

    /// <summary>Builds a machine from the given transitions.</summary>
    /// <param name="transitions">The registered transitions.</param>
    /// <returns>The machine.</returns>
    public static StatusMachine Of(params StatusTransition[] transitions)
    {
        return new StatusMachine(transitions);
    }

    /// <summary>The declared targets from a status; empty for an unknown status.</summary>
    /// <param name="from">The source status.</param>
    /// <returns>The legal target statuses.</returns>
    public IReadOnlyList<string> LegalTargets(string from)
    {
        ArgumentNullException.ThrowIfNull(from);

        return transitionsByFrom.TryGetValue(from, out var list)
            ? list.Select(t => t.To).ToArray()
            : Array.Empty<string>();
    }

    /// <summary>Returns true when the transition table declares the change.</summary>
    /// <param name="from">The source status.</param>
    /// <param name="to">The target status.</param>
    /// <returns>True when declared, false otherwise.</returns>
    public bool CanTransition(string from, string to)
    {
        return Find(from, to) is not null;
    }

    /// <summary>
    /// Evaluates a status change against the table and the entity
    /// instance. Illegal transitions are refused with the legal target
    /// list; guarded transitions evaluate the named guard against the
    /// instance and are refused fail-closed when no evaluator is
    /// registered. The UI uses the same call for the pre-check preview
    /// ("you cannot ship this order: it has no carrier set").
    /// </summary>
    /// <param name="from">The source status.</param>
    /// <param name="to">The target status.</param>
    /// <param name="instance">The entity instance the guards evaluate; null when the transition is unconditional.</param>
    /// <param name="guards">The registered guard evaluators by name; null means none.</param>
    /// <returns>The decision, with the evaluated guard name and refusal reason.</returns>
    public StatusDecision Evaluate(
        string from,
        string to,
        JsonObject? instance = null,
        IReadOnlyDictionary<string, Func<JsonObject?, StatusGuardResult>>? guards = null)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);

        var transition = Find(from, to);
        if (transition is null)
        {
            var legal = string.Join(", ", LegalTargets(from));
            return new StatusDecision(false, null,
                $"{from} -> {to} is not a legal transition; legal targets from {from}: {(legal.Length == 0 ? "none" : legal)}");
        }

        if (transition.Guard is null)
        {
            return new StatusDecision(true);
        }

        if (guards is null || !guards.TryGetValue(transition.Guard, out var evaluate))
        {
            return new StatusDecision(false, transition.Guard,
                $"guard '{transition.Guard}' has no registered evaluator; guarded transitions fail closed");
        }

        var result = evaluate(instance);
        return result.Satisfied
            ? new StatusDecision(true, transition.Guard)
            : new StatusDecision(false, transition.Guard, result.Reason);
    }

    /// <summary>The side-effect event keys of a declared transition; empty when none or undeclared.</summary>
    /// <param name="from">The source status.</param>
    /// <param name="to">The target status.</param>
    /// <returns>The event keys the host emits through the outbox.</returns>
    public IReadOnlyList<string> SideEffects(string from, string to)
    {
        return Find(from, to)?.EffectKeys ?? Array.Empty<string>();
    }

    private StatusTransition? Find(string from, string to)
    {
        return transitionsByFrom.TryGetValue(from, out var list)
            ? list.FirstOrDefault(t => string.Equals(t.To, to, StringComparison.Ordinal))
            : null;
    }
}
