using System.Text.Json.Nodes;
using ERP.Host.Data;
using ERP.ModelingPrimitives;
using ERP.SharedKernel.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// The host status service (TDS v3.0 section 6.5, milestone M16): the
/// transition tables are persisted per (module, entity) in
/// status.transition and every evaluation rebuilds the machine from the
/// rows, so a re-registration takes effect immediately. Named guards
/// resolve from DI; a guard with no registered evaluator fails closed.
/// Applying a transition emits one StatusSideEffectEvent per declared
/// effect key; the outbox event id makes the consumer side idempotent.
/// The document write itself stays with the owning plugin.
/// </summary>
public class StatusService : IStatusService
{
    private readonly ModelingDbContext _database;
    private readonly IIntegrationEventBus _eventBus;
    private readonly IReadOnlyDictionary<string, Func<JsonObject?, StatusGuardResult>> _guards;
    private readonly ILogger<StatusService> _logger;

    public StatusService(
        ModelingDbContext database,
        IIntegrationEventBus eventBus,
        IEnumerable<IStatusGuard> guards,
        ILogger<StatusService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        // Duplicate guard names fail fast at construction: an ambiguous
        // guard registry is a configuration error, not a runtime decision.
        // The cast gives the method group its target type; a bare method
        // group defeats ToDictionary's type inference.
        _guards = (guards ?? throw new ArgumentNullException(nameof(guards)))
            .ToDictionary(
                guard => guard.Name,
                guard => (Func<JsonObject?, StatusGuardResult>)guard.Evaluate);
    }

    /// <inheritdoc />
    public async Task RegisterTransitionsAsync(
        string module,
        string entity,
        IReadOnlyList<StatusTransition> transitions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(transitions);

        // The machine constructor validates the table (legal statuses, no
        // duplicate (from, to) pairs) before anything is deleted, so a bad
        // registration never wipes an existing machine.
        new StatusMachine(transitions);

        var existing = await _database.StatusTransitions
            .Where(t => t.Module == module && t.Entity == entity)
            .ToListAsync(cancellationToken);
        _database.StatusTransitions.RemoveRange(existing);
        _database.StatusTransitions.AddRange(transitions.Select(transition => new StatusTransitionRow
        {
            Module = module,
            Entity = entity,
            FromStatus = transition.From,
            ToStatus = transition.To,
            Guard = transition.Guard,
            SideEffectsJson = SerializeEffects(transition.EffectKeys),
        }));
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Status: registered {TransitionCount} transition(s) for {Module}.{Entity}",
            transitions.Count, module, entity);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetLegalTargetsAsync(
        string module, string entity, string from, CancellationToken cancellationToken = default)
    {
        var machine = await MachineAsync(module, entity, cancellationToken);
        return machine.LegalTargets(from);
    }

    /// <inheritdoc />
    public async Task<StatusPreview> PreviewAsync(
        string module,
        string entity,
        string from,
        string to,
        JsonObject? instance = null,
        CancellationToken cancellationToken = default)
    {
        var machine = await MachineAsync(module, entity, cancellationToken);
        var decision = machine.Evaluate(from, to, instance, _guards);
        return new StatusPreview(decision, machine.LegalTargets(from), machine.SideEffects(from, to));
    }

    /// <inheritdoc />
    public async Task<StatusPreview> ApplyTransitionAsync(
        string module,
        string entity,
        Guid recordId,
        string from,
        string to,
        JsonObject? instance = null,
        CancellationToken cancellationToken = default)
    {
        var preview = await PreviewAsync(module, entity, from, to, instance, cancellationToken);
        if (!preview.Decision.Allowed)
        {
            throw new InvalidOperationException(preview.Decision.Reason
                ?? $"{from} -> {to} is not an allowed transition");
        }

        // One outbox event per declared side-effect key: consumers
        // subscribe per key and dedupe on the event id.
        foreach (var effectKey in preview.EffectKeys)
        {
            await _eventBus.PublishAsync(new StatusSideEffectEvent
            {
                Module = module,
                Entity = entity,
                RecordId = recordId,
                EffectKey = effectKey,
            }, cancellationToken);
        }

        _logger.LogInformation(
            "Status: applied {From} -> {To} on {Module}.{Entity} record {RecordId} ({EffectCount} side effect(s))",
            from, to, module, entity, recordId, preview.EffectKeys.Count);
        return preview;
    }

    private async Task<StatusMachine> MachineAsync(string module, string entity, CancellationToken cancellationToken)
    {
        var rows = await _database.StatusTransitions
            .Where(t => t.Module == module && t.Entity == entity)
            .OrderBy(t => t.Id)
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            throw new KeyNotFoundException($"no status machine is registered for '{module}.{entity}'");
        }

        return new StatusMachine(rows.Select(ToTransition));
    }

    private static StatusTransition ToTransition(StatusTransitionRow row)
        => new(row.FromStatus, row.ToStatus, row.Guard, ParseEffects(row.SideEffectsJson));

    private static string? SerializeEffects(IReadOnlyList<string> effectKeys)
        => effectKeys.Count == 0 ? null : new JsonArray(effectKeys.Select(key => (JsonNode?)key).ToArray()).ToJsonString();

    private static IReadOnlyList<string>? ParseEffects(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        var parsed = JsonNode.Parse(json) as JsonArray
            ?? throw new InvalidOperationException("the side-effects column must contain a JSON array");
        return parsed.Select(node => node!.GetValue<string>()).ToList();
    }
}
