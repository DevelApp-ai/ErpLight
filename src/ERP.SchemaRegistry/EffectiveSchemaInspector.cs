using System.Text.Json.Nodes;

namespace ERP.SchemaRegistry;

/// <summary>One keyword change a layer made, read from the composition audit trail.</summary>
/// <param name="PropertyName">The property that changed; empty for entity-level changes.</param>
/// <param name="Keyword">The keyword that changed.</param>
/// <param name="OverlayName">The overlay that made the change.</param>
/// <param name="OverlayVersion">The version of the overlay that made the change.</param>
public sealed record LayerChange(
    string PropertyName,
    string Keyword,
    string OverlayName,
    string OverlayVersion);

/// <summary>
/// A concrete next step for resolving a conflict (TDS v3.0 section 12
/// correction workflow): revert the overlay, or attach an audited justified
/// override when the waiver is acceptable.
/// </summary>
/// <param name="Action">Either "revert-overlay" or "add-justified-override".</param>
/// <param name="TargetPath">The schema-relative pointer the action concerns.</param>
/// <param name="Description">What to do.</param>
public sealed record SuggestedCorrection(string Action, string TargetPath, string Description);

/// <summary>A conflict with its layer context and suggested corrections.</summary>
/// <param name="Conflict">The refused merge.</param>
/// <param name="OverlayDescription">Human-readable origin, e.g. "Company (L2) overlay 'eu-crm' v1.3.0".</param>
/// <param name="TargetPath">The schema-relative pointer the conflict concerns.</param>
/// <param name="Corrections">The correction workflow steps.</param>
public sealed record ConflictTrace(
    CompositionConflict Conflict,
    string OverlayDescription,
    string TargetPath,
    IReadOnlyList<SuggestedCorrection> Corrections);

/// <summary>
/// The effective-schema inspector (TDS v3.0 section 12): serves attribution,
/// layer diffs, conflict traces with the correction workflow, and a JSON
/// report artifact for the registry API and the demo exit criterion.
/// </summary>
public static class EffectiveSchemaInspector
{
    /// <summary>The human-readable layer name, e.g. "Company (L2)".</summary>
    public static string LayerName(SchemaLayer layer)
    {
        return layer switch
        {
            SchemaLayer.Core => "Core (L0)",
            SchemaLayer.Industry => "Industry (L1)",
            SchemaLayer.Company => "Company (L2)",
            SchemaLayer.User => "User (L3)",
            _ => layer.ToString()
        };
    }

    /// <summary>
    /// Lists every keyword change one layer made to the effective schema:
    /// property-level contributions first, then entity-level ones.
    /// </summary>
    public static IReadOnlyList<LayerChange> LayerDiff(EffectiveSchema effective, SchemaLayer layer)
    {
        ArgumentNullException.ThrowIfNull(effective);

        var changes = new List<LayerChange>();
        foreach (var property in effective.Attribution)
        {
            foreach (var contribution in property.Contributions)
            {
                if (contribution.Layer == layer)
                {
                    changes.Add(new LayerChange(
                        property.PropertyName,
                        contribution.Keyword,
                        contribution.OverlayName,
                        contribution.OverlayVersion));
                }
            }
        }

        foreach (var contribution in effective.EntityContributions)
        {
            if (contribution.Layer == layer)
            {
                changes.Add(new LayerChange(
                    string.Empty,
                    contribution.Keyword,
                    contribution.OverlayName,
                    contribution.OverlayVersion));
            }
        }

        return changes;
    }

    /// <summary>
    /// Traces a conflict to the overlay that caused it and suggests the two
    /// corrections the workflow allows: reverting the overlay change, or
    /// attaching a justified override with the exact target path.
    /// </summary>
    public static ConflictTrace TraceConflict(CompositionConflict conflict)
    {
        ArgumentNullException.ThrowIfNull(conflict);

        var targetPath = TargetPathOf(conflict);
        var corrections = new List<SuggestedCorrection>
        {
            new(
                "revert-overlay",
                targetPath,
                $"Change or remove the '{conflict.Keyword}' change in overlay " +
                $"'{conflict.OverlayName}' v{conflict.OverlayVersion} so composition passes without a waiver."),
            new(
                "add-justified-override",
                targetPath,
                $"Attach a justified override with TargetPath '{targetPath}', a recorded justification, " +
                $"and a named approver to overlay '{conflict.OverlayName}' if the waiver is acceptable.")
        };

        return new ConflictTrace(
            conflict,
            $"{LayerName(conflict.Layer)} overlay '{conflict.OverlayName}' v{conflict.OverlayVersion}",
            targetPath,
            corrections);
    }

    /// <summary>
    /// Builds the JSON report artifact served by the registry API: validity,
    /// per-property attribution, conflict traces with corrections, applied
    /// overrides, and entity-level contributions.
    /// </summary>
    public static JsonObject ToReport(EffectiveSchema effective)
    {
        ArgumentNullException.ThrowIfNull(effective);

        var properties = new JsonArray();
        foreach (var property in effective.Attribution)
        {
            var contributions = new JsonArray();
            foreach (var contribution in property.Contributions)
            {
                contributions.Add(new JsonObject
                {
                    ["layer"] = LayerName(contribution.Layer),
                    ["overlay"] = contribution.OverlayName,
                    ["overlay-version"] = contribution.OverlayVersion,
                    ["keyword"] = contribution.Keyword
                });
            }

            properties.Add(new JsonObject
            {
                ["name"] = property.PropertyName,
                ["declared-by"] = LayerName(property.DeclaredBy),
                ["contributions"] = contributions
            });
        }

        var conflicts = new JsonArray();
        foreach (var conflict in effective.Conflicts)
        {
            var corrections = new JsonArray();
            foreach (var correction in TraceConflict(conflict).Corrections)
            {
                corrections.Add(new JsonObject
                {
                    ["action"] = correction.Action,
                    ["target-path"] = correction.TargetPath,
                    ["description"] = correction.Description
                });
            }

            conflicts.Add(new JsonObject
            {
                ["property"] = conflict.PropertyName,
                ["keyword"] = conflict.Keyword,
                ["reason"] = conflict.Reason,
                ["layer"] = LayerName(conflict.Layer),
                ["overlay"] = conflict.OverlayName,
                ["overlay-version"] = conflict.OverlayVersion,
                ["target-path"] = TargetPathOf(conflict),
                ["corrections"] = corrections
            });
        }

        var appliedOverrides = new JsonArray();
        foreach (var applied in effective.AppliedOverrides)
        {
            appliedOverrides.Add(new JsonObject
            {
                ["target-path"] = applied.TargetPath,
                ["overlay"] = applied.OverlayName,
                ["overlay-version"] = applied.OverlayVersion,
                ["justification"] = applied.Justification,
                ["author"] = applied.Author
            });
        }

        var entityContributions = new JsonArray();
        foreach (var contribution in effective.EntityContributions)
        {
            entityContributions.Add(new JsonObject
            {
                ["layer"] = LayerName(contribution.Layer),
                ["overlay"] = contribution.OverlayName,
                ["overlay-version"] = contribution.OverlayVersion,
                ["keyword"] = contribution.Keyword
            });
        }

        return new JsonObject
        {
            ["valid"] = effective.IsValid,
            ["property-count"] = effective.Attribution.Count,
            ["conflict-count"] = effective.Conflicts.Count,
            ["properties"] = properties,
            ["conflicts"] = conflicts,
            ["applied-overrides"] = appliedOverrides,
            ["entity-contributions"] = entityContributions
        };
    }

    /// <summary>
    /// Reconstructs the schema-relative pointer a conflict refers to, matching
    /// how the composition engine reports PropertyName and Keyword.
    /// </summary>
    private static string TargetPathOf(CompositionConflict conflict)
    {
        // Removal conflicts carry the "false" marker; the pointer drops it.
        var keyword = conflict.Keyword;
        if (keyword.EndsWith("/false", StringComparison.Ordinal))
        {
            keyword = keyword[..^"/false".Length];
        }

        if (conflict.PropertyName.Length == 0)
        {
            return keyword;
        }

        if (string.Equals(keyword, "false", StringComparison.Ordinal))
        {
            return $"properties/{conflict.PropertyName}";
        }

        return $"properties/{conflict.PropertyName}/{keyword}";
    }
}
