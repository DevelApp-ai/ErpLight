using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ERP.SchemaRegistry;

namespace ERP.ModelingPrimitives;

/// <summary>
/// Hierarchy options carried by the x-erplight.hierarchy annotation
/// (TDS v3.0 section 6.1): whether the ltree path column is materialized
/// and the structural depth limit. Cycles are always forbidden; the only
/// legal value for the cycles member.
/// </summary>
/// <param name="MaterializePath">True when the ltree read-model path is maintained for the entity.</param>
/// <param name="MaxDepth">Structural depth limit; null means unlimited.</param>
public sealed record HierarchyOptions(bool MaterializePath = true, int? MaxDepth = null)
{
    /// <summary>
    /// Reads the options from an entity schema's x-erplight.hierarchy
    /// annotation. Missing or partial annotations fall back to the
    /// defaults (path materialization on, unlimited depth).
    /// </summary>
    /// <param name="entitySchema">The entity schema document.</param>
    /// <returns>The declared hierarchy options.</returns>
    public static HierarchyOptions FromSchema(JsonObject entitySchema)
    {
        ArgumentNullException.ThrowIfNull(entitySchema);

        return entitySchema[ErpAnnotations.Hierarchy] is JsonObject annotation
            ? FromAnnotation(annotation)
            : new HierarchyOptions();
    }

    /// <summary>Reads the options from the annotation object itself.</summary>
    /// <param name="annotation">The x-erplight.hierarchy annotation value.</param>
    /// <returns>The declared hierarchy options.</returns>
    public static HierarchyOptions FromAnnotation(JsonObject annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);

        var materializePath = true;
        if (annotation["path"] is JsonValue pathFlag && pathFlag.TryGetValue<bool>(out var flag))
        {
            materializePath = flag;
        }

        int? maxDepth = null;
        if (annotation["maxDepth"] is JsonValue depthValue)
        {
            // Authored nodes carry the CLR backing type, parsed nodes carry a
            // JSON element; try the exact type before the wider fallback.
            if (depthValue.TryGetValue<int>(out var depth))
            {
                maxDepth = depth;
            }
            else if (depthValue.TryGetValue<double>(out var wide) && Math.Truncate(wide) == wide)
            {
                maxDepth = (int)wide;
            }
        }

        return new HierarchyOptions(materializePath, maxDepth);
    }
}

/// <summary>The outcome of a hierarchy rule check.</summary>
/// <param name="Allowed">True when the operation passes the hierarchy rules.</param>
/// <param name="Reason">Human-readable refusal reason; null when allowed.</param>
public sealed record HierarchyDecision(bool Allowed, string? Reason = null)
{
    /// <summary>A passing decision with no refusal reason.</summary>
    /// <returns>The allowed decision.</returns>
    public static HierarchyDecision Ok() => new(true);
}

/// <summary>
/// The hierarchy engine (TDS v3.0 section 6.1). Adjacency list is the write
/// model: these guards run on every reparent so a move that would make an
/// ancestor a descendant, or that exceeds the declared depth, is refused
/// before save. ltree is the read model: BuildPath materializes the
/// PostgreSQL ltree value for the generated path column (one indexed
/// subtree scan). The engine is storage-agnostic: callers pass a parent
/// lookup delegate, so EF, in-memory tests and the drift-gate lane all
/// reuse the same rules.
/// </summary>
public static class Hierarchy
{
    /// <summary>PostgreSQL ltree labels allow alphanumerics and underscores only.</summary>
    private static readonly Regex SafeSegment = new("^[A-Za-z0-9_]+$", RegexOptions.Compiled);

    /// <summary>
    /// Walks the ancestor chain nearest-first. A visited set stops the walk
    /// on malformed cyclic data instead of looping forever.
    /// </summary>
    /// <typeparam name="TId">The node id type.</typeparam>
    /// <param name="nodeId">The node to walk from.</param>
    /// <param name="parentOf">Delegate returning the parent id, null at the root.</param>
    /// <returns>The ancestor ids, nearest parent first; empty at the root.</returns>
    public static IReadOnlyList<TId> Ancestors<TId>(TId nodeId, Func<TId, TId?> parentOf)
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(parentOf);

        var ancestors = new List<TId>();
        var visited = new HashSet<TId> { nodeId };
        var current = parentOf(nodeId);
        while (current is not null)
        {
            if (!visited.Add(current))
            {
                break;
            }

            ancestors.Add(current);
            current = parentOf(current);
        }

        return ancestors;
    }

    /// <summary>Returns the node depth: 0 at the root, 1 below it, and so on.</summary>
    /// <typeparam name="TId">The node id type.</typeparam>
    /// <param name="nodeId">The node to measure.</param>
    /// <param name="parentOf">Delegate returning the parent id, null at the root.</param>
    /// <returns>The number of ancestors.</returns>
    public static int Depth<TId>(TId nodeId, Func<TId, TId?> parentOf)
        where TId : notnull
    {
        return Ancestors(nodeId, parentOf).Count;
    }

    /// <summary>
    /// Validates reparenting a node (a null new parent moves it to the
    /// root). Checks, in order: self-parenting, the cycle rule (the new
    /// parent must not be a descendant of the node), and the declared
    /// maxDepth. The caller remains responsible for the parent existing.
    /// </summary>
    /// <typeparam name="TId">The node id type.</typeparam>
    /// <param name="nodeId">The node being moved.</param>
    /// <param name="newParentId">The candidate parent, null for a root move.</param>
    /// <param name="parentOf">Delegate returning the parent id, null at the root.</param>
    /// <param name="options">The hierarchy options declared by the entity.</param>
    /// <returns>The decision with a refusal reason, or the allowed decision.</returns>
    public static HierarchyDecision ValidateNewParent<TId>(
        TId nodeId,
        TId? newParentId,
        Func<TId, TId?> parentOf,
        HierarchyOptions options)
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(parentOf);
        ArgumentNullException.ThrowIfNull(options);

        if (newParentId is not null && EqualityComparer<TId>.Default.Equals(newParentId, nodeId))
        {
            return new HierarchyDecision(false, "a node cannot be its own parent");
        }

        if (newParentId is not null)
        {
            var parentAncestors = Ancestors(newParentId, parentOf);
            if (parentAncestors.Contains(nodeId))
            {
                return new HierarchyDecision(false,
                    "the new parent is a descendant of the node; the move would create a cycle");
            }
        }

        if (options.MaxDepth is int maxDepth)
        {
            var parentDepth = newParentId is null ? 0 : Depth(newParentId, parentOf);
            if (parentDepth + 1 > maxDepth)
            {
                return new HierarchyDecision(false,
                    $"the move would place the node at depth {parentDepth + 1}, beyond the declared maxDepth {maxDepth}");
            }
        }

        return HierarchyDecision.Ok();
    }

    /// <summary>
    /// Materializes the ltree path of a node, root segment first
    /// ("root.mid.leaf"). Segments must be legal ltree labels; the parent
    /// chain must be acyclic. Used by the write path to maintain the
    /// generated path column next to the adjacency list.
    /// </summary>
    /// <typeparam name="TId">The node id type.</typeparam>
    /// <param name="nodeId">The node to build the path for.</param>
    /// <param name="parentOf">Delegate returning the parent id, null at the root.</param>
    /// <param name="segmentOf">Delegate returning the path segment of a node.</param>
    /// <returns>The dot-separated materialized path, root first.</returns>
    public static string BuildPath<TId>(TId nodeId, Func<TId, TId?> parentOf, Func<TId, string> segmentOf)
        where TId : notnull
    {
        ArgumentNullException.ThrowIfNull(parentOf);
        ArgumentNullException.ThrowIfNull(segmentOf);

        var segments = new List<string>();
        var visited = new HashSet<TId> { nodeId };
        var current = nodeId;
        while (true)
        {
            var segment = segmentOf(current);
            if (!SafeSegment.IsMatch(segment))
            {
                throw new InvalidOperationException(
                    $"segment '{segment}' is not a valid ltree label (alphanumerics and underscores only)");
            }

            segments.Add(segment);
            var parent = parentOf(current);
            if (parent is null)
            {
                break;
            }

            if (!visited.Add(parent))
            {
                throw new InvalidOperationException(
                    "the parent chain contains a cycle; the ltree path cannot be materialized");
            }

            current = parent;
        }

        segments.Reverse();
        return string.Join(".", segments);
    }
}
