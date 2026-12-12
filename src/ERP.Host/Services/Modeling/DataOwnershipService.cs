using System.Text.Json.Nodes;
using ERP.Host.Data;
using ERP.ModelingPrimitives;
using ERP.SharedKernel.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// The host data ownership service (TDS v3.0 section 6.8, milestone M16):
/// the storage-backed owner and derivation registries. Every rule check
/// delegates to the ownership engine: writes to registered derived fields
/// are refused with the owning field ("correct it at the source"), and
/// the stale-fields view reports registered copies whose value no longer
/// matches the source. When a source changes, the propagation plan is
/// emitted as one outbox event per target; consumers apply the copies
/// keyed on the event id.
/// </summary>
public class DataOwnershipService : IDataOwnershipService
{
    private readonly ModelingDbContext _database;
    private readonly IIntegrationEventBus _eventBus;
    private readonly ILogger<DataOwnershipService> _logger;

    public DataOwnershipService(
        ModelingDbContext database,
        IIntegrationEventBus eventBus,
        ILogger<DataOwnershipService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<OwnershipOwnerEntry> RegisterOwnerAsync(
        DataOwner owner, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (string.IsNullOrWhiteSpace(owner.Id))
        {
            throw new InvalidOperationException("the owner id is required");
        }

        var existing = await _database.Owners.FirstOrDefaultAsync(
            o => o.Id == owner.Id, cancellationToken);
        var row = existing ?? new OwnershipOwnerEntry { Id = owner.Id };
        row.Role = owner.Role;
        row.Team = owner.Team;
        if (existing is null)
        {
            _database.Owners.Add(row);
        }

        await _database.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Ownership: registered owner '{OwnerId}'", owner.Id);
        return row;
    }

    /// <inheritdoc />
    public async Task<OwnershipDerivationEntry> RegisterDerivationAsync(
        Derivation derivation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(derivation);
        if (string.IsNullOrWhiteSpace(derivation.SourcePath))
        {
            throw new InvalidOperationException("the derivation source path is required");
        }

        if (derivation.TargetPaths.Count == 0)
        {
            throw new InvalidOperationException("a derivation needs at least one target path");
        }

        var row = new OwnershipDerivationEntry
        {
            Id = Guid.NewGuid(),
            SourcePath = derivation.SourcePath,
            TargetPathsJson = new JsonArray(derivation.TargetPaths.Select(path => (JsonNode?)path).ToArray()).ToJsonString(),
            Transform = derivation.Transform,
            Version = derivation.Version,
        };
        _database.Derivations.Add(row);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Ownership: registered derivation of {TargetCount} copy/copies from '{SourcePath}'",
            derivation.TargetPaths.Count, derivation.SourcePath);
        return row;
    }

    /// <inheritdoc />
    public async Task<OwnershipDecision> ValidateWriteAsync(
        string fieldPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fieldPath);
        return DataOwnership.ValidateWrite(fieldPath, await DerivationsAsync(cancellationToken));
    }

    /// <inheritdoc />
    public async Task<OwnershipDecision> ValidateDerivedFromAsync(
        string derivedFrom, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(derivedFrom);
        return DataOwnership.ValidateDerivedFrom(derivedFrom, await DerivationsAsync(cancellationToken));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PropagationTarget>> PropagateAsync(
        string sourcePath, string? sourceValue, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);

        var plan = DataOwnership.PlanPropagation(sourcePath, await DerivationsAsync(cancellationToken));
        if (plan.Count == 0)
        {
            return plan;
        }

        // One outbox event per target: consumers apply the copy keyed on
        // the event id, so a redelivered event is a no-op.
        foreach (var target in plan)
        {
            await _eventBus.PublishAsync(new FieldPropagationPlannedEvent
            {
                SourcePath = target.SourcePath,
                SourceValue = sourceValue,
                TargetPath = target.TargetPath,
                Transform = target.Transform,
            }, cancellationToken);
        }

        _logger.LogInformation(
            "Ownership: propagation of '{SourcePath}' planned to {TargetCount} target(s)",
            sourcePath, plan.Count);
        return plan;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> FindStaleCopiesAsync(
        string sourcePath,
        string? sourceValue,
        IReadOnlyList<DerivedCopy> copies,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(copies);
        return DataOwnership.FindStaleCopies(
            sourcePath, sourceValue, copies, await DerivationsAsync(cancellationToken));
    }

    private async Task<List<Derivation>> DerivationsAsync(CancellationToken cancellationToken)
        => (await _database.Derivations
            .OrderBy(d => d.Id)
            .ToListAsync(cancellationToken))
            .Select(ToDerivation)
            .ToList();

    private static Derivation ToDerivation(OwnershipDerivationEntry row)
    {
        var targets = JsonNode.Parse(row.TargetPathsJson) as JsonArray
            ?? throw new InvalidOperationException(
                $"the derivation row '{row.Id}' has a malformed target paths column");
        return new Derivation(
            row.SourcePath,
            targets.Select(node => node!.GetValue<string>()).ToList(),
            row.Transform,
            row.Version);
    }
}
