using System.Text.Json.Nodes;

namespace ERP.SchemaRegistry;

/// <summary>One keyword change an overlay contributed to a property or the entity.</summary>
/// <param name="Layer">The layer of the overlay that contributed.</param>
/// <param name="OverlayName">The name of the overlay that contributed.</param>
/// <param name="OverlayVersion">The version of the overlay that contributed.</param>
/// <param name="Keyword">The keyword that changed relative to its property, e.g. "type", "maxLength", "required", or "properties/street/type" for nested keywords.</param>
public sealed record KeywordContribution(
    SchemaLayer Layer,
    string OverlayName,
    string OverlayVersion,
    string Keyword);

/// <summary>
/// Attribution for one effective property (TDS v3.0 section 12): which layer
/// declared it and every keyword change overlays applied to it, in
/// application order.
/// </summary>
/// <param name="PropertyName">The effective property name.</param>
/// <param name="DeclaredBy">The layer whose schema first declared the property.</param>
/// <param name="Contributions">Keyword changes overlays applied after declaration.</param>
public sealed record PropertyAttribution(
    string PropertyName,
    SchemaLayer DeclaredBy,
    IReadOnlyList<KeywordContribution> Contributions);

/// <summary>
/// A merge the composition rules refused (TDS v3.0 section 12): a
/// relaxation, retype, removal, or unresolvable keyword collision that
/// arrived without a justified override.
/// </summary>
/// <param name="PropertyName">The top-level property the conflict concerns; empty for entity-level conflicts.</param>
/// <param name="Keyword">The keyword that collided, relative to the property, e.g. "type", "maxLength", "false" for removals, "properties/street/type" for nested keywords.</param>
/// <param name="Reason">Human-readable explanation including the schema-relative pointer.</param>
/// <param name="Layer">The layer of the refused overlay.</param>
/// <param name="OverlayName">The name of the refused overlay.</param>
/// <param name="OverlayVersion">The version of the refused overlay.</param>
public sealed record CompositionConflict(
    string PropertyName,
    string Keyword,
    string Reason,
    SchemaLayer Layer,
    string OverlayName,
    string OverlayVersion);

/// <summary>
/// The result of composition: the effective schema plus the audit trail the
/// inspector serves. Compositions with conflicts still return the schema
/// merged up to each refusal so callers can diagnose problems.
/// </summary>
/// <param name="Schema">The composed entity schema (never null, always a copy).</param>
/// <param name="Attribution">Per-property declaration and contribution trails.</param>
/// <param name="Conflicts">Merges that were refused; empty when the composition is valid.</param>
/// <param name="AppliedOverrides">Justified overrides composition honored, in application order.</param>
/// <param name="EntityContributions">Keyword changes overlays made at the entity level.</param>
public sealed record EffectiveSchema(
    JsonObject Schema,
    IReadOnlyList<PropertyAttribution> Attribution,
    IReadOnlyList<CompositionConflict> Conflicts,
    IReadOnlyList<AppliedOverride> AppliedOverrides,
    IReadOnlyList<KeywordContribution> EntityContributions)
{
    /// <summary>True when no overlay was refused.</summary>
    public bool IsValid => Conflicts.Count == 0;
}

/// <summary>
/// The most-restrictive-wins overlay composition engine (TDS v3.0 sections
/// 4.3 and 12). Overlays are applied in layer order, Industry, then Company,
/// then User; each overlay may only add or tighten. Relaxations, retypes,
/// removals, and unresolvable keyword collisions are refused unless the
/// overlay carries a justified override for the exact target path.
/// </summary>
public static class CompositionEngine
{
    /// <summary>Bound keywords where the smaller value is the more restrictive.</summary>
    private static readonly HashSet<string> MaxBoundKeywords = new(StringComparer.Ordinal)
    {
        "maximum", "exclusiveMaximum", "maxLength", "maxItems", "maxProperties"
    };

    /// <summary>Bound keywords where the larger value is the more restrictive.</summary>
    private static readonly HashSet<string> MinBoundKeywords = new(StringComparer.Ordinal)
    {
        "minimum", "exclusiveMinimum", "minLength", "minItems", "minProperties"
    };

    /// <summary>
    /// Composes the core entity schema with overlays. The caller supplies
    /// overlays in non-decreasing layer order; every overlay must sit above
    /// Core. Neither the core document nor the overlay documents are mutated.
    /// </summary>
    /// <param name="core">The canonical core schema.</param>
    /// <param name="overlays">Overlays in layer order; multiple overlays may share a layer.</param>
    /// <returns>The effective schema and its audit trail; check <see cref="EffectiveSchema.IsValid"/>.</returns>
    public static EffectiveSchema Compose(JsonObject core, params OverlayDocument[] overlays)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(overlays);

        // Arrange: validate layer ordering before any merge work.
        var previousLayer = SchemaLayer.Core;
        foreach (var overlay in overlays)
        {
            ArgumentNullException.ThrowIfNull(overlay);
            if (overlay.Layer <= SchemaLayer.Core)
            {
                throw new ArgumentException(
                    $"Overlay '{overlay.Name}' must come from a layer above Core.");
            }

            if (overlay.Layer < previousLayer)
            {
                throw new ArgumentException(
                    $"Overlay '{overlay.Name}' (layer {overlay.Layer}) arrives after layer " +
                    $"{previousLayer}; overlays must be applied in layer order.");
            }

            previousLayer = overlay.Layer;
        }

        var state = new CompositionState();
        var effective = (JsonObject)SchemaNodes.CloneNode(core);

        // Seed attribution: core properties are declared by the Core layer.
        if (effective["properties"] is JsonObject coreProperties)
        {
            foreach (var entry in coreProperties)
            {
                state.DeclareProperty(entry.Key, SchemaLayer.Core);
            }
        }

        // Act: merge each overlay in order.
        foreach (var overlay in overlays)
        {
            ApplyOverlay(effective, overlay, state);
        }

        var attribution = state.Properties
            .Select(pair => new PropertyAttribution(
                pair.Key,
                pair.Value.DeclaredBy,
                pair.Value.Contributions))
            .ToList();

        return new EffectiveSchema(
            effective,
            attribution,
            state.Conflicts,
            state.AppliedOverrides,
            state.EntityContributions);
    }

    /// <summary>Applies one overlay document to the composed entity schema.</summary>
    private static void ApplyOverlay(JsonObject effective, OverlayDocument overlay, CompositionState state)
    {
        // Properties first, so required merging sees fresh attribution entries.
        if (overlay.Schema.ContainsKey("properties"))
        {
            if (overlay.Schema["properties"] is not JsonObject overlayProperties)
            {
                throw new ArgumentException($"Overlay '{overlay.Name}' has a non-object 'properties' value.");
            }

            foreach (var entry in overlayProperties.ToList())
            {
                ApplyPropertyOverlay(effective, entry.Key, entry.Value, overlay, state);
            }
        }

        foreach (var entry in overlay.Schema.ToList())
        {
            if (entry.Key == "properties")
            {
                continue;
            }

            if (entry.Key == "required")
            {
                MergeEntityRequired(effective, entry.Value, overlay, state);
                continue;
            }

            if (entry.Value is null)
            {
                continue;
            }

            MergeKeyword(effective, entry.Key, overlay.Schema, string.Empty, string.Empty, overlay, state);
        }
    }

    /// <summary>Merges one overlay property (add, tighten, or removal attempt).</summary>
    private static void ApplyPropertyOverlay(
        JsonObject effective,
        string name,
        JsonNode? overlayNode,
        OverlayDocument overlay,
        CompositionState state)
    {
        if (overlayNode is null)
        {
            throw new ArgumentException(
                $"Overlay '{overlay.Name}' declares property '{name}' with a null schema.");
        }

        var properties = effective["properties"] as JsonObject;
        if (properties is null)
        {
            if (effective.ContainsKey("properties"))
            {
                throw new ArgumentException("The composed schema has a non-object 'properties' value.");
            }

            properties = new JsonObject();
            effective["properties"] = properties;
        }

        // Removal: draft 2020-12 expresses "drop this property" as a false schema.
        if (SchemaNodes.IsFalseSchema(overlayNode))
        {
            if (!properties.ContainsKey(name))
            {
                return;
            }

            var path = $"properties/{name}";
            var justified = FindOverride(overlay, path);
            if (justified is not null)
            {
                properties.Remove(name);
                RemoveFromRequired(effective, name);
                state.Properties.Remove(name);
                state.AppliedOverrides.Add(new AppliedOverride(
                    path, overlay.Name, overlay.Version, justified.Justification, justified.Author));
            }
            else
            {
                state.Conflicts.Add(new CompositionConflict(
                    name,
                    "false",
                    $"overlay would remove property '{name}' at '{path}'; removal needs a justified override",
                    overlay.Layer,
                    overlay.Name,
                    overlay.Version));
            }

            return;
        }

        // Additive declaration of a brand-new property.
        if (!properties.TryGetPropertyValue(name, out var existingNode))
        {
            properties[name] = SchemaNodes.CloneNode(overlayNode);
            state.DeclareProperty(name, overlay.Layer);
            RecordDeclarationContributions(overlayNode, name, overlay, state);
            return;
        }

        // A lower layer forbids the property; only a justified override may touch it.
        if (SchemaNodes.IsFalseSchema(existingNode))
        {
            var path = $"properties/{name}";
            var justified = FindOverride(overlay, path);
            if (justified is not null)
            {
                properties[name] = SchemaNodes.CloneNode(overlayNode);
                state.AppliedOverrides.Add(new AppliedOverride(
                    path, overlay.Name, overlay.Version, justified.Justification, justified.Author));
                RecordDeclarationContributions(overlayNode, name, overlay, state);
            }
            else
            {
                state.Conflicts.Add(new CompositionConflict(
                    name,
                    "false",
                    $"property '{name}' is forbidden by a lower layer; changing it at '{path}' needs a justified override",
                    overlay.Layer,
                    overlay.Name,
                    overlay.Version));
            }

            return;
        }

        // The existing schema is boolean "true": the overlay tightens anything to its constraints.
        if (existingNode is not JsonObject existingProperty)
        {
            if (existingNode is JsonValue existingValue && existingValue.TryGetValue<bool>(out var allowed) && allowed)
            {
                properties[name] = SchemaNodes.CloneNode(overlayNode);
                RecordDeclarationContributions(overlayNode, name, overlay, state);
                return;
            }

            throw new ArgumentException(
                $"Property '{name}' in the composed schema is neither an object nor a boolean schema.");
        }

        if (overlayNode is not JsonObject overlayProperty)
        {
            // Boolean "true" imposes nothing; any other non-object schema is malformed.
            if (overlayNode is JsonValue overlayValue && overlayValue.TryGetValue<bool>(out var allowed) && allowed)
            {
                return;
            }

            throw new ArgumentException(
                $"Overlay '{overlay.Name}' declares property '{name}' with a schema that is neither an object nor a boolean.");
        }

        // Keyword-by-keyword merge with most-restrictive-wins semantics.
        MergeKeywordSet(existingProperty, overlayProperty, name, $"properties/{name}", overlay, state);
    }

    /// <summary>Dispatches one keyword merge to its rule.</summary>
    private static void MergeKeyword(
        JsonObject target,
        string keyword,
        JsonObject overlaySchema,
        string propertyName,
        string path,
        OverlayDocument overlay,
        CompositionState state)
    {
        switch (keyword)
        {
            case "type":
                MergeType(target, overlaySchema, propertyName, path, overlay, state);
                break;
            case "enum":
                MergeEnum(target, overlaySchema, propertyName, path, overlay, state);
                break;
            case "pattern":
                MergePattern(target, overlaySchema, propertyName, path, overlay, state);
                break;
            case "allOf":
                MergeAllOf(target, overlaySchema, propertyName, path, overlay, state);
                break;
            case "additionalProperties":
                MergeAdditionalProperties(target, keyword, overlaySchema, propertyName, path, overlay, state);
                break;
            case "properties":
                MergeNestedProperties(target, overlaySchema, propertyName, path, overlay, state);
                break;
            case "items":
                MergeItems(target, overlaySchema, propertyName, path, overlay, state);
                break;
            case "required":
                // Entity-level required is routed by ApplyOverlay; this is the nested case.
                MergeNestedRequired(target, overlaySchema[keyword], propertyName, path, overlay, state);
                break;
            default:
                if (MaxBoundKeywords.Contains(keyword))
                {
                    MergeBound(target, keyword, overlaySchema, propertyName, path, overlay, state, isMax: true);
                }
                else if (MinBoundKeywords.Contains(keyword))
                {
                    MergeBound(target, keyword, overlaySchema, propertyName, path, overlay, state, isMax: false);
                }
                else if (IsAnnotation(keyword))
                {
                    MergeAnnotation(target, keyword, overlaySchema[keyword]!, propertyName, path, overlay, state);
                }
                else
                {
                    MergeGenericKeyword(target, keyword, overlaySchema[keyword]!, propertyName, path, overlay, state);
                }

                break;
        }
    }

    /// <summary>
    /// Type merge: the intersection of the type sets. An empty intersection
    /// is a retype and needs a justified override.
    /// </summary>
    private static void MergeType(
        JsonObject target,
        JsonObject overlaySchema,
        string propertyName,
        string path,
        OverlayDocument overlay,
        CompositionState state)
    {
        var existingTypes = SchemaNodes.TypeSet(target["type"]);
        if (existingTypes.Count == 0)
        {
            if (target.ContainsKey("type"))
            {
                MergeGenericKeyword(target, "type", overlaySchema["type"]!, propertyName, path, overlay, state);
                return;
            }

            target["type"] = SchemaNodes.CloneNode(overlaySchema["type"]!);
            state.AddPropertyContribution(propertyName, path, "type", overlay);
            return;
        }

        var overlayTypes = SchemaNodes.TypeSet(overlaySchema["type"]);
        if (overlayTypes.Count == 0)
        {
            MergeGenericKeyword(target, "type", overlaySchema["type"]!, propertyName, path, overlay, state);
            return;
        }

        var overlaySet = overlayTypes.ToHashSet(StringComparer.Ordinal);
        var intersection = existingTypes.Where(type => overlaySet.Contains(type)).ToList();
        if (intersection.Count == 0)
        {
            var conflictPath = $"{path}/type";
            var justified = FindOverride(overlay, conflictPath);
            if (justified is not null)
            {
                target["type"] = SchemaNodes.CloneNode(overlaySchema["type"]!);
                state.AppliedOverrides.Add(new AppliedOverride(
                    conflictPath, overlay.Name, overlay.Version, justified.Justification, justified.Author));
                state.AddPropertyContribution(propertyName, path, "type", overlay);
            }
            else
            {
                state.Conflicts.Add(new CompositionConflict(
                    propertyName,
                    Label(propertyName, path, "type"),
                    $"type sets do not intersect at '{conflictPath}'; retyping needs a justified override",
                    overlay.Layer,
                    overlay.Name,
                    overlay.Version));
            }

            return;
        }

        JsonNode merged = intersection.Count == 1
            ? JsonValue.Create(intersection[0])
            : new JsonArray(intersection.Select(type => (JsonNode?)JsonValue.Create(type)).ToArray());
        if (!SchemaNodes.ValueEquals(target["type"], merged))
        {
            target["type"] = merged;
            state.AddPropertyContribution(propertyName, path, "type", overlay);
        }
    }

    /// <summary>
    /// Enum merge: the intersection of the value sets. An empty intersection
    /// needs a justified override; a smaller intersection is a tightening.
    /// </summary>
    private static void MergeEnum(
        JsonObject target,
        JsonObject overlaySchema,
        string propertyName,
        string path,
        OverlayDocument overlay,
        CompositionState state)
    {
        if (target["enum"] is not JsonArray existingValues)
        {
            if (target.ContainsKey("enum"))
            {
                MergeGenericKeyword(target, "enum", overlaySchema["enum"]!, propertyName, path, overlay, state);
                return;
            }

            target["enum"] = SchemaNodes.CloneNode(overlaySchema["enum"]!);
            state.AddPropertyContribution(propertyName, path, "enum", overlay);
            return;
        }

        if (overlaySchema["enum"] is not JsonArray overlayValues)
        {
            MergeGenericKeyword(target, "enum", overlaySchema["enum"]!, propertyName, path, overlay, state);
            return;
        }

        var overlayForms = overlayValues
            .Select(value => value?.ToJsonString() ?? "null")
            .ToHashSet(StringComparer.Ordinal);
        var intersection = existingValues
            .Where(value => overlayForms.Contains(value?.ToJsonString() ?? "null"))
            .ToList();

        if (intersection.Count == 0)
        {
            var conflictPath = $"{path}/enum";
            var justified = FindOverride(overlay, conflictPath);
            if (justified is not null)
            {
                target["enum"] = SchemaNodes.CloneNode(overlayValues);
                state.AppliedOverrides.Add(new AppliedOverride(
                    conflictPath, overlay.Name, overlay.Version, justified.Justification, justified.Author));
                state.AddPropertyContribution(propertyName, path, "enum", overlay);
            }
            else
            {
                state.Conflicts.Add(new CompositionConflict(
                    propertyName,
                    Label(propertyName, path, "enum"),
                    $"enum value sets do not intersect at '{conflictPath}'; retyping needs a justified override",
                    overlay.Layer,
                    overlay.Name,
                    overlay.Version));
            }

            return;
        }

        var merged = new JsonArray(intersection
            .Select(value => value is null ? null : SchemaNodes.CloneNode(value))
            .ToArray());
        if (!SchemaNodes.ValueEquals(target["enum"], merged))
        {
            target["enum"] = merged;
            state.AddPropertyContribution(propertyName, path, "enum", overlay);
        }
    }

    /// <summary>
    /// Bound merge: the smaller max and the larger min win (most restrictive
    /// wins). A relaxation needs a justified override.
    /// </summary>
    private static void MergeBound(
        JsonObject target,
        string keyword,
        JsonObject overlaySchema,
        string propertyName,
        string path,
        OverlayDocument overlay,
        CompositionState state,
        bool isMax)
    {
        var overlayValue = SchemaNodes.NumericValue(overlaySchema[keyword]);
        if (overlayValue is null)
        {
            MergeGenericKeyword(target, keyword, overlaySchema[keyword]!, propertyName, path, overlay, state);
            return;
        }

        var existingValue = SchemaNodes.NumericValue(target[keyword]);
        if (existingValue is null)
        {
            if (target.ContainsKey(keyword))
            {
                MergeGenericKeyword(target, keyword, overlaySchema[keyword]!, propertyName, path, overlay, state);
                return;
            }

            target[keyword] = SchemaNodes.CloneNode(overlaySchema[keyword]!);
            state.AddPropertyContribution(propertyName, path, keyword, overlay);
            return;
        }

        var tightens = isMax ? overlayValue < existingValue : overlayValue > existingValue;
        var relaxes = isMax ? overlayValue > existingValue : overlayValue < existingValue;
        if (tightens)
        {
            target[keyword] = SchemaNodes.CloneNode(overlaySchema[keyword]!);
            state.AddPropertyContribution(propertyName, path, keyword, overlay);
        }
        else if (relaxes)
        {
            var conflictPath = $"{path}/{keyword}";
            var justified = FindOverride(overlay, conflictPath);
            if (justified is not null)
            {
                target[keyword] = SchemaNodes.CloneNode(overlaySchema[keyword]!);
                state.AppliedOverrides.Add(new AppliedOverride(
                    conflictPath, overlay.Name, overlay.Version, justified.Justification, justified.Author));
                state.AddPropertyContribution(propertyName, path, keyword, overlay);
            }
            else
            {
                state.Conflicts.Add(new CompositionConflict(
                    propertyName,
                    Label(propertyName, path, keyword),
                    $"overlay would relax '{keyword}' at '{conflictPath}'; relaxation needs a justified override",
                    overlay.Layer,
                    overlay.Name,
                    overlay.Version));
            }
        }
    }

    /// <summary>
    /// Pattern merge: patterns always stack additively; the overlay pattern
    /// is appended as an allOf entry so both constraints apply.
    /// </summary>
    private static void MergePattern(
        JsonObject target,
        JsonObject overlaySchema,
        string propertyName,
        string path,
        OverlayDocument overlay,
        CompositionState state)
    {
        if (overlaySchema["pattern"] is not JsonValue patternValue ||
            !patternValue.TryGetValue<string>(out var pattern))
        {
            MergeGenericKeyword(target, "pattern", overlaySchema["pattern"]!, propertyName, path, overlay, state);
            return;
        }

        // Skip when the same pattern already constrains the target.
        if (target["pattern"] is JsonValue existingPattern &&
            existingPattern.TryGetValue<string>(out var current) &&
            string.Equals(current, pattern, StringComparison.Ordinal))
        {
            return;
        }

        var allOf = target["allOf"] as JsonArray;
        var isNew = allOf is null;
        if (isNew && target.ContainsKey("allOf"))
        {
            MergeGenericKeyword(target, "pattern", overlaySchema["pattern"]!, propertyName, path, overlay, state);
            return;
        }

        allOf ??= new JsonArray();
        foreach (var entry in allOf)
        {
            if (entry is JsonObject constraint &&
                constraint["pattern"] is JsonValue candidate &&
                candidate.TryGetValue<string>(out var existing) &&
                string.Equals(existing, pattern, StringComparison.Ordinal))
            {
                return;
            }
        }

        allOf.Add(new JsonObject { ["pattern"] = pattern });
        if (isNew)
        {
            target["allOf"] = allOf;
        }

        state.AddPropertyContribution(propertyName, path, "pattern", overlay);
    }

    /// <summary>AllOf merge: unknown entries are appended; duplicates are skipped.</summary>
    private static void MergeAllOf(
        JsonObject target,
        JsonObject overlaySchema,
        string propertyName,
        string path,
        OverlayDocument overlay,
        CompositionState state)
    {
        if (overlaySchema["allOf"] is not JsonArray overlayEntries)
        {
            MergeGenericKeyword(target, "allOf", overlaySchema["allOf"]!, propertyName, path, overlay, state);
            return;
        }

        var allOf = target["allOf"] as JsonArray;
        var isNew = allOf is null;
        if (isNew && target.ContainsKey("allOf"))
        {
            MergeGenericKeyword(target, "allOf", overlaySchema["allOf"]!, propertyName, path, overlay, state);
            return;
        }

        allOf ??= new JsonArray();
        var existingForms = allOf
            .Select(entry => entry?.ToJsonString() ?? "null")
            .ToHashSet(StringComparer.Ordinal);
        var added = false;
        foreach (var entry in overlayEntries.ToList())
        {
            if (existingForms.Add(entry?.ToJsonString() ?? "null"))
            {
                allOf.Add(entry is null ? null : SchemaNodes.CloneNode(entry));
                added = true;
            }
        }

        if (added)
        {
            if (isNew)
            {
                target["allOf"] = allOf;
            }

            state.AddPropertyContribution(propertyName, path, "allOf", overlay);
        }
    }

    /// <summary>
    /// AdditionalProperties merge: "false" always wins, because forbidding
    /// extras is the most restrictive outcome. Nothing ever loosens it.
    /// </summary>
    private static void MergeAdditionalProperties(
        JsonObject target,
        string keyword,
        JsonObject overlaySchema,
        string propertyName,
        string path,
        OverlayDocument overlay,
        CompositionState state)
    {
        if (!SchemaNodes.IsFalseSchema(overlaySchema[keyword]))
        {
            return;
        }

        if (SchemaNodes.IsFalseSchema(target[keyword]))
        {
            return;
        }

        target[keyword] = JsonValue.Create(false);
        state.AddPropertyContribution(propertyName, path, keyword, overlay);
    }

    /// <summary>Nested properties merge: recursion with full pointer paths.</summary>
    private static void MergeNestedProperties(
        JsonObject target,
        JsonObject overlaySchema,
        string propertyName,
        string path,
        OverlayDocument overlay,
        CompositionState state)
    {
        if (overlaySchema["properties"] is not JsonObject overlayProperties)
        {
            MergeGenericKeyword(target, "properties", overlaySchema["properties"]!, propertyName, path, overlay, state);
            return;
        }

        var targetProperties = target["properties"] as JsonObject;
        var isNew = targetProperties is null;
        if (isNew && target.ContainsKey("properties"))
        {
            MergeGenericKeyword(target, "properties", overlaySchema["properties"]!, propertyName, path, overlay, state);
            return;
        }

        targetProperties ??= new JsonObject();
        var touched = false;
        foreach (var entry in overlayProperties.ToList())
        {
            var nestedPath = $"{path}/properties/{entry.Key}";
            if (SchemaNodes.IsFalseSchema(entry.Value))
            {
                if (targetProperties.ContainsKey(entry.Key))
                {
                    var justified = FindOverride(overlay, nestedPath);
                    if (justified is not null)
                    {
                        targetProperties.Remove(entry.Key);
                        RemoveFromRequired(target, entry.Key);
                        touched = true;
                        state.AppliedOverrides.Add(new AppliedOverride(
                            nestedPath, overlay.Name, overlay.Version, justified.Justification, justified.Author));
                    }
                    else
                    {
                        state.Conflicts.Add(new CompositionConflict(
                            propertyName,
                            Label(propertyName, path, $"properties/{entry.Key}/false"),
                            $"overlay would remove nested property '{entry.Key}' at '{nestedPath}'; removal needs a justified override",
                            overlay.Layer,
                            overlay.Name,
                            overlay.Version));
                    }
                }

                continue;
            }

            if (entry.Value is null)
            {
                continue;
            }

            if (targetProperties.TryGetPropertyValue(entry.Key, out var existingNested))
            {
                if (existingNested is JsonObject nestedTarget && entry.Value is JsonObject nestedOverlay)
                {
                    MergeKeywordSet(nestedTarget, nestedOverlay, propertyName, nestedPath, overlay, state);
                }
                else if (SchemaNodes.IsFalseSchema(existingNested))
                {
                    state.Conflicts.Add(new CompositionConflict(
                        propertyName,
                        Label(propertyName, path, $"properties/{entry.Key}"),
                        $"nested property '{entry.Key}' at '{nestedPath}' is forbidden by a lower layer; overriding it needs a justified override",
                        overlay.Layer,
                        overlay.Name,
                        overlay.Version));
                }
                else if (existingNested is JsonValue existingValue &&
                    existingValue.TryGetValue<bool>(out var allowed) && allowed)
                {
                    targetProperties[entry.Key] = SchemaNodes.CloneNode(entry.Value);
                    touched = true;
                }
                else
                {
                    state.Conflicts.Add(new CompositionConflict(
                        propertyName,
                        Label(propertyName, path, $"properties/{entry.Key}"),
                        $"nested property '{entry.Key}' at '{nestedPath}' has a schema shape the merge rules do not combine",
                        overlay.Layer,
                        overlay.Name,
                        overlay.Version));
                }
            }
            else
            {
                targetProperties[entry.Key] = SchemaNodes.CloneNode(entry.Value);
                touched = true;
            }
        }

        if (touched)
        {
            if (isNew)
            {
                target["properties"] = targetProperties;
            }

            state.AddPropertyContribution(propertyName, path, "properties", overlay);
        }
    }

    /// <summary>Items merge: recursion for array item schemas.</summary>
    private static void MergeItems(
        JsonObject target,
        JsonObject overlaySchema,
        string propertyName,
        string path,
        OverlayDocument overlay,
        CompositionState state)
    {
        if (overlaySchema["items"] is not JsonObject overlayItems)
        {
            MergeGenericKeyword(target, "items", overlaySchema["items"]!, propertyName, path, overlay, state);
            return;
        }

        if (target["items"] is JsonObject targetItems)
        {
            MergeKeywordSet(targetItems, overlayItems, propertyName, $"{path}/items", overlay, state);
            return;
        }

        if (target.ContainsKey("items"))
        {
            MergeGenericKeyword(target, "items", overlaySchema["items"]!, propertyName, path, overlay, state);
            return;
        }

        target["items"] = SchemaNodes.CloneNode(overlayItems);
        state.AddPropertyContribution(propertyName, path, "items", overlay);
    }

    /// <summary>Required merge inside nested object schemas: a plain union.</summary>
    private static void MergeNestedRequired(
        JsonObject target,
        JsonNode? overlayValue,
        string propertyName,
        string path,
        OverlayDocument overlay,
        CompositionState state)
    {
        var names = SchemaNodes.StringItems(overlayValue);
        if (names.Count == 0)
        {
            return;
        }

        var required = target["required"] as JsonArray;
        var isNew = required is null;
        if (isNew && target.ContainsKey("required"))
        {
            return;
        }

        required ??= new JsonArray();
        var existing = SchemaNodes.StringItems(required).ToHashSet(StringComparer.Ordinal);
        var added = false;
        foreach (var name in names)
        {
            if (existing.Add(name))
            {
                required.Add(name);
                added = true;
            }
        }

        if (added)
        {
            if (isNew)
            {
                target["required"] = required;
            }

            state.AddPropertyContribution(propertyName, path, "required", overlay);
        }
    }

    /// <summary>Required merge at the entity level: a union that also feeds property attribution.</summary>
    private static void MergeEntityRequired(
        JsonObject effective,
        JsonNode? overlayValue,
        OverlayDocument overlay,
        CompositionState state)
    {
        var names = SchemaNodes.StringItems(overlayValue);
        if (names.Count == 0)
        {
            return;
        }

        var required = effective["required"] as JsonArray;
        var isNew = required is null;
        if (isNew && effective.ContainsKey("required"))
        {
            throw new ArgumentException("The composed schema has a non-array 'required' value.");
        }

        required ??= new JsonArray();
        var existing = SchemaNodes.StringItems(required).ToHashSet(StringComparer.Ordinal);
        var added = false;
        foreach (var name in names)
        {
            if (existing.Add(name))
            {
                required.Add(name);
                added = true;
                state.AddPropertyContribution(name, $"properties/{name}", "required", overlay);
            }
        }

        if (added)
        {
            if (isNew)
            {
                effective["required"] = required;
            }

            state.EntityContributions.Add(new KeywordContribution(
                overlay.Layer, overlay.Name, overlay.Version, "required"));
        }
    }

    /// <summary>Annotation merge: a higher layer replaces annotation values.</summary>
    private static void MergeAnnotation(
        JsonObject target,
        string keyword,
        JsonNode overlayValue,
        string propertyName,
        string path,
        OverlayDocument overlay,
        CompositionState state)
    {
        if (SchemaNodes.ValueEquals(target[keyword], overlayValue))
        {
            return;
        }

        target[keyword] = SchemaNodes.CloneNode(overlayValue);
        state.AddPropertyContribution(propertyName, path, keyword, overlay);
    }

    /// <summary>
    /// Fallback merge for unhandled keywords: absent means additive add,
    /// equal means no change, different values collide and need a justified
    /// override (TDS v3.0 section 12: refuse what the rules cannot combine).
    /// </summary>
    private static void MergeGenericKeyword(
        JsonObject target,
        string keyword,
        JsonNode overlayValue,
        string propertyName,
        string path,
        OverlayDocument overlay,
        CompositionState state)
    {
        if (!target.ContainsKey(keyword))
        {
            target[keyword] = SchemaNodes.CloneNode(overlayValue);
            state.AddPropertyContribution(propertyName, path, keyword, overlay);
            return;
        }

        if (SchemaNodes.ValueEquals(target[keyword], overlayValue))
        {
            return;
        }

        var conflictPath = path.Length == 0 ? keyword : $"{path}/{keyword}";
        var justified = FindOverride(overlay, conflictPath);
        if (justified is not null)
        {
            target[keyword] = SchemaNodes.CloneNode(overlayValue);
            state.AppliedOverrides.Add(new AppliedOverride(
                conflictPath, overlay.Name, overlay.Version, justified.Justification, justified.Author));
            state.AddPropertyContribution(propertyName, path, keyword, overlay);
        }
        else
        {
            state.Conflicts.Add(new CompositionConflict(
                propertyName,
                Label(propertyName, path, keyword),
                $"keyword '{keyword}' collides at '{conflictPath}' and the merge rules do not combine it",
                overlay.Layer,
                overlay.Name,
                overlay.Version));
        }
    }

    /// <summary>Merges every keyword of an overlay object schema into a target schema.</summary>
    private static void MergeKeywordSet(
        JsonObject target,
        JsonObject overlayProperty,
        string propertyName,
        string path,
        OverlayDocument overlay,
        CompositionState state)
    {
        foreach (var entry in overlayProperty.ToList())
        {
            if (entry.Value is null)
            {
                continue;
            }

            MergeKeyword(target, entry.Key, overlayProperty, propertyName, path, overlay, state);
        }
    }

    /// <summary>Records a contribution for every keyword of a newly declared property.</summary>
    private static void RecordDeclarationContributions(
        JsonNode declaredSchema,
        string propertyName,
        OverlayDocument overlay,
        CompositionState state)
    {
        if (declaredSchema is JsonObject declared)
        {
            foreach (var keyword in declared)
            {
                state.AddPropertyContribution(
                    propertyName, $"properties/{propertyName}", keyword.Key, overlay);
            }
        }
    }

    /// <summary>Removes a name from the entity-level required list, if present.</summary>
    private static void RemoveFromRequired(JsonObject effective, string name)
    {
        if (effective["required"] is not JsonArray required)
        {
            return;
        }

        for (var i = required.Count - 1; i >= 0; i--)
        {
            if (required[i] is JsonValue value &&
                value.TryGetValue<string>(out var text) &&
                string.Equals(text, name, StringComparison.Ordinal))
            {
                required.RemoveAt(i);
            }
        }
    }

    /// <summary>Annotation keywords: metadata that a higher layer may replace.</summary>
    private static bool IsAnnotation(string keyword)
    {
        return keyword is "title" or "description" or "default" or "examples" or "deprecated"
            or "readOnly" or "writeOnly" or "$comment"
            || keyword.StartsWith("x-", StringComparison.Ordinal);
    }

    /// <summary>
    /// The label a keyword change carries in the audit trail: the plain
    /// keyword at the top of a property (or the entity), and the pointer
    /// remainder relative to the property for nested keywords.
    /// </summary>
    private static string Label(string propertyName, string path, string keyword)
    {
        var prefix = propertyName.Length == 0 ? string.Empty : $"properties/{propertyName}";
        if (path.Length <= prefix.Length)
        {
            return keyword;
        }

        return path.Substring(prefix.Length + 1) + "/" + keyword;
    }

    /// <summary>Finds the justified override for an exact target path, if the overlay carries one.</summary>
    private static JustifiedOverride? FindOverride(OverlayDocument overlay, string path)
    {
        foreach (var candidate in overlay.Overrides)
        {
            if (string.Equals(candidate.TargetPath, path, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>Mutable merge state shared across overlays for one composition run.</summary>
    private sealed class CompositionState
    {
        public List<CompositionConflict> Conflicts { get; } = new();

        public List<AppliedOverride> AppliedOverrides { get; } = new();

        public List<KeywordContribution> EntityContributions { get; } = new();

        public Dictionary<string, PropertyBuilder> Properties { get; } = new(StringComparer.Ordinal);

        public void DeclareProperty(string name, SchemaLayer layer)
        {
            Properties[name] = new PropertyBuilder(layer);
        }

        public void AddPropertyContribution(string name, string path, string keyword, OverlayDocument overlay)
        {
            // The empty name marks entity-level changes.
            if (name.Length == 0)
            {
                EntityContributions.Add(new KeywordContribution(
                    overlay.Layer, overlay.Name, overlay.Version, keyword));
                return;
            }

            if (Properties.TryGetValue(name, out var builder))
            {
                builder.Contributions.Add(new KeywordContribution(
                    overlay.Layer, overlay.Name, overlay.Version, Label(name, path, keyword)));
            }
        }

        public sealed class PropertyBuilder
        {
            public PropertyBuilder(SchemaLayer declaredBy)
            {
                DeclaredBy = declaredBy;
            }

            public SchemaLayer DeclaredBy { get; }

            public List<KeywordContribution> Contributions { get; } = new();
        }
    }
}
