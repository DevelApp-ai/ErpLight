namespace ERP.ModelingPrimitives;

/// <summary>
/// A category node in a taxonomy registry (TDS v3.0 section 6.4).
/// Categories are data, not schema: the registry is a per-tenant tree
/// (hierarchy per section 6.1) that entities reference as categoryRefs.
/// </summary>
/// <param name="Id">The category id.</param>
/// <param name="ParentId">The parent category id, null at a tenant root.</param>
/// <param name="Name">The category name.</param>
/// <param name="Sealed">A sealed category refuses new children without approval.</param>
/// <param name="TenantId">The owning tenant; null is the shared tenant. Per-tenant roots coexist in one registry.</param>
public sealed record CategoryNode(Guid Id, Guid? ParentId, string Name, bool Sealed = false, Guid? TenantId = null);

/// <summary>The outcome of a taxonomy rule check.</summary>
/// <param name="Allowed">True when the operation passes the taxonomy rules.</param>
/// <param name="Reason">Human-readable refusal reason; null when allowed.</param>
public sealed record TaxonomyDecision(bool Allowed, string? Reason = null)
{
    /// <summary>A passing decision with no refusal reason.</summary>
    /// <returns>The allowed decision.</returns>
    public static TaxonomyDecision Ok() => new(true);
}

/// <summary>
/// The taxonomy engine (TDS v3.0 section 6.4). The rules that guard the
/// category tree are code so they apply on every write path: sealed
/// categories refuse new children, and retiring a category that entities
/// still reference (or that still has children) is refused. The tree
/// shape itself is guarded by the hierarchy engine (section 6.1): adding
/// a fresh node cannot cycle, and moving a category runs
/// Hierarchy.ValidateNewParent.
/// </summary>
public static class Taxonomy
{
    /// <summary>The breadcrumb separator used by pickers in the UI contract.</summary>
    public const string BreadcrumbSeparator = " > ";

    /// <summary>
    /// Validates adding a child under a parent category. A sealed category
    /// refuses new children; unsealing is the approval path.
    /// </summary>
    /// <param name="parent">The candidate parent category.</param>
    /// <returns>The decision with a refusal reason, or the allowed decision.</returns>
    public static TaxonomyDecision ValidateAddChild(CategoryNode parent)
    {
        ArgumentNullException.ThrowIfNull(parent);

        return parent.Sealed
            ? new TaxonomyDecision(false,
                $"category '{parent.Name}' is sealed; new children require an unseal approval first")
            : TaxonomyDecision.Ok();
    }

    /// <summary>
    /// Retire-with-usage-check: refuses retiring a category that entities
    /// still reference or that still has children. References must be
    /// retired first, and children retired or moved first.
    /// </summary>
    /// <param name="node">The category being retired.</param>
    /// <param name="usageCount">How many entities still reference the category.</param>
    /// <param name="childCount">How many child categories the category still has.</param>
    /// <returns>The decision with a refusal reason, or the allowed decision.</returns>
    public static TaxonomyDecision ValidateRetire(CategoryNode node, int usageCount, int childCount)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentOutOfRangeException.ThrowIfNegative(usageCount);
        ArgumentOutOfRangeException.ThrowIfNegative(childCount);

        if (usageCount > 0)
        {
            return new TaxonomyDecision(false,
                $"category '{node.Name}' is still referenced (usage count {usageCount}); retire the references first");
        }

        if (childCount > 0)
        {
            return new TaxonomyDecision(false,
                $"category '{node.Name}' still has {childCount} child categor{(childCount == 1 ? "y" : "ies")}; retire or move them first");
        }

        return TaxonomyDecision.Ok();
    }

    /// <summary>
    /// Builds the breadcrumb path of a category root-first
    /// ("Electronics &gt; Laptops" style) for pickers and search.
    /// </summary>
    /// <param name="nodeId">The category to build the breadcrumb for.</param>
    /// <param name="nodeOf">Delegate returning the category node for an id, null when unknown.</param>
    /// <returns>The breadcrumb, root first; a single name at the root.</returns>
    public static string PathOf(Guid nodeId, Func<Guid, CategoryNode?> nodeOf)
    {
        ArgumentNullException.ThrowIfNull(nodeOf);

        var names = new List<string>();
        var visited = new HashSet<Guid> { nodeId };
        var current = nodeId;
        while (nodeOf(current) is { } node)
        {
            names.Add(node.Name);
            if (node.ParentId is not { } parentId || !visited.Add(parentId))
            {
                break;
            }

            current = parentId;
        }

        names.Reverse();
        return string.Join(BreadcrumbSeparator, names);
    }
}
