using System.Text.Json.Nodes;

namespace ERP.SchemaRegistry;

/// <summary>
/// The model layers from TDS v3.0 section 4.1. The numeric order is the
/// composition order: overlays are applied Core, Industry, Company, User,
/// and lower layers are authoritative where overlays would relax them.
/// </summary>
public enum SchemaLayer
{
    /// <summary>L0: core ERP entities, code-first, generated canonical schemas.</summary>
    Core = 0,

    /// <summary>L1: industry modules (plugins); may add and constrain, never remove or retype.</summary>
    Industry = 1,

    /// <summary>L2: company overlays, pure JSON Schema, admin-authored, no code.</summary>
    Company = 2,

    /// <summary>L3: user fields, pure JSON Schema fragments, per user or team scope.</summary>
    User = 3
}

/// <summary>
/// One overlay document entering composition. The overrides are the audited
/// escape hatch from TDS v3.0 section 13 decision 2: a constraint that would
/// otherwise conflict (relaxation, retype, removal) applies only when a
/// matching justified override is attached to the overlay.
/// </summary>
/// <param name="Layer">The layer the overlay belongs to.</param>
/// <param name="Name">Human-readable overlay name (for attribution and audit).</param>
/// <param name="Version">Overlay version (registry versions are additive-only).</param>
/// <param name="Schema">The overlay schema document (entity-shaped: properties, required).</param>
/// <param name="Overrides">Justified overrides carried by this overlay.</param>
public sealed record OverlayDocument(
    SchemaLayer Layer,
    string Name,
    string Version,
    JsonObject Schema,
    IReadOnlyList<JustifiedOverride> Overrides)
{
    public OverlayDocument(
        SchemaLayer layer,
        string name,
        string version,
        JsonObject schema)
        : this(layer, name, version, schema, Array.Empty<JustifiedOverride>())
    {
    }
}

/// <summary>
/// A justified override (TDS v3.0 section 13 decision 2): the explicit,
/// audited waiver that lets an overlay win where the merge rules would
/// refuse it.
/// </summary>
/// <param name="TargetPath">
/// The merge target as a schema-relative pointer, e.g.
/// <c>properties/certificateNo</c> for a property or <c>required</c> for the
/// entity-level required list.
/// </param>
/// <param name="Justification">Why the override is acceptable; recorded in the audit trail.</param>
/// <param name="Author">Who approved the override.</param>
public sealed record JustifiedOverride(string TargetPath, string Justification, string Author);

/// <summary>An override that composition actually applied, for the audit trail.</summary>
/// <param name="TargetPath">The merge target the override was applied to.</param>
/// <param name="OverlayName">The overlay that carried the override.</param>
/// <param name="OverlayVersion">The overlay version that carried the override.</param>
/// <param name="Justification">The recorded justification.</param>
/// <param name="Author">The recorded approver.</param>
public sealed record AppliedOverride(
    string TargetPath,
    string OverlayName,
    string OverlayVersion,
    string Justification,
    string Author);

/// <summary>
/// Dependency-light helpers shared by the versioning rules and the
/// composition engine. JsonNode has reference equality and no deep-clone
/// API on .NET 8, so value equality and cloning are implemented here.
/// </summary>
internal static class SchemaNodes
{
    /// <summary>Deep-copies a node via serialize/parse round-trip.</summary>
    public static JsonNode CloneNode(JsonNode node)
    {
        return JsonNode.Parse(node.ToJsonString())!;
    }

    /// <summary>Value equality for scalar JsonNodes via canonical serialization.</summary>
    public static bool ValueEquals(JsonNode? left, JsonNode? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        return string.Equals(left.ToJsonString(), right.ToJsonString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Reads a numeric node as double; returns null for non-numeric values
    /// (bounds keywords must be numbers, so callers treat null as absent).
    /// Several storage types are tried because TryGetValue only succeeds for
    /// the exact backing type of created (non-parsed) values.
    /// </summary>
    public static double? NumericValue(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<double>(out var number))
        {
            return number;
        }

        if (value.TryGetValue<int>(out var integer))
        {
            return integer;
        }

        if (value.TryGetValue<long>(out var longInteger))
        {
            return longInteger;
        }

        if (value.TryGetValue<decimal>(out var decimalNumber))
        {
            return (double)decimalNumber;
        }

        return null;
    }

    /// <summary>
    /// The type set of a property schema: "type" as a string becomes a
    /// one-element list, an array stays an array; absent returns empty.
    /// </summary>
    public static IReadOnlyList<string> TypeSet(JsonNode? typeNode)
    {
        if (typeNode is JsonValue value && value.TryGetValue<string>(out var single))
        {
            return new[] { single };
        }

        if (typeNode is JsonArray array)
        {
            var types = new List<string>();
            foreach (var item in array)
            {
                if (item is JsonValue itemValue && itemValue.TryGetValue<string>(out var text))
                {
                    types.Add(text);
                }
            }

            return types;
        }

        return Array.Empty<string>();
    }

    /// <summary>
    /// True when the node is the boolean schema "false" (a prohibition, the
    /// only way an overlay can express removal inside draft 2020-12).
    /// </summary>
    public static bool IsFalseSchema(JsonNode? node)
    {
        return node is JsonValue value && value.TryGetValue<bool>(out var flag) && !flag;
    }

    /// <summary>The string items of a JSON array; non-arrays yield empty.</summary>
    public static IReadOnlyList<string> StringItems(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return Array.Empty<string>();
        }

        var items = new List<string>();
        foreach (var item in array)
        {
            if (item is JsonValue value && value.TryGetValue<string>(out var text))
            {
                items.Add(text);
            }
        }

        return items;
    }
}
