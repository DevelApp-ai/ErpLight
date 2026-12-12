namespace ERP.ModelingPrimitives;

/// <summary>
/// An owner registry entry (TDS v3.0 section 6.8): owner ids resolve to
/// roles and teams so field tooltips can say who owns the truth
/// ("owned by Finance: master data").
/// </summary>
/// <param name="Id">The owner id used in x-erplight.data-owner annotations.</param>
/// <param name="Role">The owning role.</param>
/// <param name="Team">The owning team, when the role alone is not specific enough.</param>
public sealed record DataOwner(string Id, string Role, string? Team = null);

/// <summary>
/// A derivation registry entry (TDS v3.0 section 6.8): a source-of-truth
/// field and the derived copies projected from it, versioned like
/// schemas. Registered sources are the authority: x-erplight.derived-from
/// values must reference one.
/// </summary>
/// <param name="SourcePath">The owning field's path (e.g. "party/email").</param>
/// <param name="TargetPaths">The derived copies' paths.</param>
/// <param name="Transform">A named transform applied host-side; null means identity copy.</param>
/// <param name="Version">The registry entry version, schema-versioning rules apply.</param>
public sealed record Derivation(
    string SourcePath,
    IReadOnlyList<string> TargetPaths,
    string? Transform = null,
    string? Version = null);

/// <summary>A propagation unit produced when a source-of-truth field changes.</summary>
/// <param name="SourcePath">The changed owning field.</param>
/// <param name="TargetPath">The derived copy to update.</param>
/// <param name="Transform">The named transform to apply; null means identity copy.</param>
public sealed record PropagationTarget(string SourcePath, string TargetPath, string? Transform);

/// <summary>A derived copy's current value, for mismatch detection.</summary>
/// <param name="TargetPath">The derived copy's path.</param>
/// <param name="TargetValue">The derived copy's current value.</param>
public sealed record DerivedCopy(string TargetPath, string? TargetValue);

/// <summary>The outcome of an ownership rule check.</summary>
/// <param name="Allowed">True when the operation passes the ownership rules.</param>
/// <param name="Reason">Human-readable refusal reason; null when allowed.</param>
public sealed record OwnershipDecision(bool Allowed, string? Reason = null)
{
    /// <summary>A passing decision with no refusal reason.</summary>
    /// <returns>The allowed decision.</returns>
    public static OwnershipDecision Ok() => new(true);
}

/// <summary>
/// The data ownership engine (TDS v3.0 section 6.8): corrections happen
/// at the source and propagate downstream, never as local edits of
/// copies. The engine supplies the pure rules: derived fields are
/// read-only in every write path (refused with a link to the owning
/// field), derived-from references must be registered sources, and the
/// outbox-driven propagation consumers plan their work from the same
/// registry, with a mismatch detector that reports copies that have not
/// caught up.
/// </summary>
public static class DataOwnership
{
    /// <summary>
    /// Resolves an owner id against the owner registry (TDS v3.0 section
    /// 6.8: owner ids resolve to roles and parties).
    /// </summary>
    /// <param name="ownerId">The owner id from the annotation.</param>
    /// <param name="owners">The owner registry.</param>
    /// <returns>The resolved owner.</returns>
    /// <exception cref="KeyNotFoundException">When the owner id is not registered.</exception>
    public static DataOwner ResolveOwner(string ownerId, IReadOnlyList<DataOwner> owners)
    {
        ArgumentNullException.ThrowIfNull(ownerId);
        ArgumentNullException.ThrowIfNull(owners);

        var owner = owners.FirstOrDefault(o => string.Equals(o.Id, ownerId, StringComparison.Ordinal));
        return owner ?? throw new KeyNotFoundException($"owner id '{ownerId}' is not registered in the owner registry");
    }

    /// <summary>
    /// Refuses writes to derived fields (read-only in every write path:
    /// API, MCP tools, forms): "correct at the source". The refusal names
    /// the owning field so the UI can link to it.
    /// </summary>
    /// <param name="fieldPath">The field being written.</param>
    /// <param name="derivations">The derivation registry.</param>
    /// <returns>The decision with the owning field link, or the allowed decision.</returns>
    public static OwnershipDecision ValidateWrite(string fieldPath, IReadOnlyList<Derivation> derivations)
    {
        ArgumentNullException.ThrowIfNull(fieldPath);
        ArgumentNullException.ThrowIfNull(derivations);

        var owning = derivations.FirstOrDefault(d =>
            d.TargetPaths.Contains(fieldPath, StringComparer.Ordinal));
        return owning is null
            ? OwnershipDecision.Ok()
            : new OwnershipDecision(false,
                $"'{fieldPath}' is a derived field owned by '{owning.SourcePath}'; correct it at the source and the propagation updates the copies");
    }

    /// <summary>
    /// Guard rule: an x-erplight.derived-from value must reference a
    /// registered source in the derivation registry.
    /// </summary>
    /// <param name="derivedFrom">The referenced source path.</param>
    /// <param name="derivations">The derivation registry.</param>
    /// <returns>The decision, refusing unregistered sources.</returns>
    public static OwnershipDecision ValidateDerivedFrom(string derivedFrom, IReadOnlyList<Derivation> derivations)
    {
        ArgumentNullException.ThrowIfNull(derivedFrom);
        ArgumentNullException.ThrowIfNull(derivations);

        return derivations.Any(d => string.Equals(d.SourcePath, derivedFrom, StringComparison.Ordinal))
            ? OwnershipDecision.Ok()
            : new OwnershipDecision(false,
                $"derived-from references '{derivedFrom}', which is not a registered source in the derivation registry");
    }

    /// <summary>
    /// Plans the propagation work when a source-of-truth field changes:
    /// every registered target of that source, across derivation entries.
    /// The host's idempotent outbox consumers consume this plan.
    /// </summary>
    /// <param name="sourcePath">The changed owning field.</param>
    /// <param name="derivations">The derivation registry.</param>
    /// <returns>The propagation targets, registry order.</returns>
    public static IReadOnlyList<PropagationTarget> PlanPropagation(
        string sourcePath,
        IReadOnlyList<Derivation> derivations)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(derivations);

        return derivations
            .Where(d => string.Equals(d.SourcePath, sourcePath, StringComparison.Ordinal))
            .SelectMany(d => d.TargetPaths.Select(target =>
                new PropagationTarget(d.SourcePath, target, d.Transform)))
            .ToList();
    }

    /// <summary>
    /// Mismatch detection (TDS v3.0 section 6.8): reports the registered
    /// copies whose current value no longer matches the source value, the
    /// staleness indicator behind the data-quality view. Identity
    /// transforms compare directly; named transforms are applied host-side
    /// before the comparison.
    /// </summary>
    /// <param name="sourcePath">The owning field.</param>
    /// <param name="sourceValue">The source's current value.</param>
    /// <param name="copies">The derived copies' current values.</param>
    /// <param name="derivations">The derivation registry.</param>
    /// <returns>The stale target paths, registry order.</returns>
    public static IReadOnlyList<string> FindStaleCopies(
        string sourcePath,
        string? sourceValue,
        IReadOnlyList<DerivedCopy> copies,
        IReadOnlyList<Derivation> derivations)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(copies);
        ArgumentNullException.ThrowIfNull(derivations);

        var expected = PlanPropagation(sourcePath, derivations);
        var actual = copies
            .GroupBy(c => c.TargetPath, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().TargetValue, StringComparer.Ordinal);

        return expected
            .Where(t => !actual.TryGetValue(t.TargetPath, out var value)
                || !string.Equals(value, sourceValue, StringComparison.Ordinal))
            .Select(t => t.TargetPath)
            .ToList();
    }
}
