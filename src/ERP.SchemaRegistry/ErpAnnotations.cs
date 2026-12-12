
using System.Text.Json.Nodes;

namespace ERP.SchemaRegistry;

/// <summary>
/// The x-erplight annotation vocabulary (TDS v3.0 section 4.3): extension
/// keywords that ride along inside entity schemas. Draft 2020-12 allows
/// unknown keywords, so the vocabulary is spec-legal; validators must carry
/// the annotations through composition instead of dropping them, and the
/// guard tests require them on the fields they govern.
/// </summary>
public static class ErpAnnotations
{
    /// <summary>Widget hints, section grouping, progressive-disclosure order, unit.</summary>
    public const string Ui = "x-erplight.ui";

    /// <summary>Personal-data category (identifier / contact / sensitive / special-category).</summary>
    public const string PersonalData = "x-erplight.personal-data";

    /// <summary>Retention class code resolved by policy tables.</summary>
    public const string Retention = "x-erplight.retention";

    /// <summary>Audit level (none / changes / full-with-before-after).</summary>
    public const string Audit = "x-erplight.audit";

    /// <summary>AI exposure level, assistant hints and HITL risk tier.</summary>
    public const string Ai = "x-erplight.ai";

    /// <summary>Storage hints: promote-to-column candidates, hot-path flags.</summary>
    public const string Storage = "x-erplight.storage";

    /// <summary>Owning role or team of a field; the source-of-truth anchor (TDS v3.0 section 6.8).</summary>
    public const string DataOwner = "x-erplight.data-owner";

    /// <summary>Marks a field as a projection of an owner field (TDS v3.0 section 6.8).</summary>
    public const string DerivedFrom = "x-erplight.derived-from";

    /// <summary>Hierarchy declaration for adjacency-list entities (TDS v3.0 section 6.1): path materialization, depth limit, cycle policy.</summary>
    public const string Hierarchy = "x-erplight.hierarchy";

    /// <summary>All vocabulary keys, in declaration order.</summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        Ui, PersonalData, Retention, Audit, Ai, Storage, DataOwner, DerivedFrom,
        Hierarchy
    };

    /// <summary>
    /// GDPR personal-data categories from TDS v3.0 section 4.3
    /// (identifier, contact, sensitive, special-category).
    /// </summary>
    public static readonly IReadOnlyList<string> PersonalDataCategories = new[]
    {
        "identifier", "contact", "sensitive", "special-category"
    };

    /// <summary>Audit levels from TDS v3.0 section 4.3.</summary>
    public static readonly IReadOnlyList<string> AuditLevels = new[]
    {
        "none", "changes", "full-with-before-after"
    };

    /// <summary>AI exposure levels from TDS v3.0 section 4.3 (x-erplight.ai).</summary>
    public static readonly IReadOnlyList<string> AiExposureLevels = new[]
    {
        "never-exposed", "summary-only", "full"
    };

    /// <summary>Returns true when the keyword belongs to the annotation vocabulary.</summary>
    public static bool IsErpAnnotation(string keyword)
    {
        return All.Contains(keyword, StringComparer.Ordinal);
    }

    /// <summary>
    /// Validates the annotation shapes inside a schema document: personal-data
    /// annotations must carry a known category, audit annotations a known
    /// level, AI annotations a known exposure level, and data-owner
    /// annotations a non-empty owner. This is the structural half of the
    /// guard-test rule set (TDS v3.0 sections 4.3 and 11); the presence rules
    /// (owner on every L0/L1 field, annotations on personal-data fields)
    /// live in the drift-gate lane where the layer of each schema is known.
    /// </summary>
    /// <param name="schema">The schema document to walk.</param>
    /// <returns>One issue per malformed annotation, empty when all are well-formed.</returns>
    public static IReadOnlyList<AnnotationIssue> ValidateAnnotationShapes(JsonObject schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        var issues = new List<AnnotationIssue>();
        Walk(schema, string.Empty, issues);
        return issues;
    }

    private static void Walk(JsonNode node, string path, List<AnnotationIssue> issues)
    {
        if (node is not JsonObject obj)
        {
            return;
        }

        foreach (var (keyword, value) in obj)
        {
            var childPath = path.Length == 0 ? keyword : path + "/" + keyword;

            switch (keyword)
            {
                case PersonalData:
                    ValidateCategory(childPath, value, keyword, PersonalDataCategories, issues);
                    break;
                case Audit:
                    ValidateCategory(childPath, value, keyword, AuditLevels, issues);
                    break;
                case Ai:
                    ValidateCategory(childPath, value, keyword, AiExposureLevels, issues);
                    break;
                case Hierarchy:
                    ValidateHierarchy(childPath, value, issues);
                    break;
                case DataOwner:
                    if (value is not JsonValue owner || !owner.TryGetValue<string>(out var text)
                        || string.IsNullOrWhiteSpace(text))
                    {
                        issues.Add(new AnnotationIssue(childPath, DataOwner,
                            "must be a non-empty string naming the owning role or team"));
                    }

                    break;
            }

            if (value is JsonObject or JsonArray)
            {
                Walk(value, childPath, issues);
            }
        }
    }

    private static void ValidateCategory(
        string path,
        JsonNode? value,
        string keyword,
        IReadOnlyList<string> allowed,
        List<AnnotationIssue> issues)
    {
        if (value is not JsonObject obj || obj["category"] is not JsonValue category
            || !category.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
        {
            issues.Add(new AnnotationIssue(path, keyword,
                "must be an object with a non-empty string 'category'"));
            return;
        }

        if (!allowed.Contains(text, StringComparer.Ordinal))
        {
            issues.Add(new AnnotationIssue(path, text,
                "category must be one of: " + string.Join(", ", allowed)));
        }
    }

    private static void ValidateHierarchy(string path, JsonNode? value, List<AnnotationIssue> issues)
    {
        if (value is not JsonObject obj)
        {
            issues.Add(new AnnotationIssue(path, Hierarchy,
                "must be an object with optional path, maxDepth and cycles members"));
            return;
        }

        if (obj.TryGetPropertyValue("path", out var pathValue)
            && (pathValue is not JsonValue pathFlag || !pathFlag.TryGetValue<bool>(out _)))
        {
            issues.Add(new AnnotationIssue(path + "/path", Hierarchy,
                "'path' must be a boolean (true materializes the ltree path column)"));
        }

        if (obj.TryGetPropertyValue("maxDepth", out var depthValue) && !IsPositiveInteger(depthValue))
        {
            issues.Add(new AnnotationIssue(path + "/maxDepth", Hierarchy,
                "'maxDepth' must be a positive integer"));
        }

        if (obj.TryGetPropertyValue("cycles", out var cyclesValue)
            && (cyclesValue is not JsonValue cyclesFlag
                || !cyclesFlag.TryGetValue<string>(out var cycles)
                || !string.Equals(cycles, "forbidden", StringComparison.Ordinal)))
        {
            issues.Add(new AnnotationIssue(path + "/cycles", Hierarchy,
                "'cycles' must be \"forbidden\""));
        }
    }

    private static bool IsPositiveInteger(JsonNode? value)
    {
        if (value is not JsonValue number)
        {
            return false;
        }

        // Authored nodes carry the CLR backing type, parsed nodes carry a
        // JSON element; try the exact type before the wider fallback.
        if (number.TryGetValue<int>(out var depth))
        {
            return depth >= 1;
        }

        return number.TryGetValue<double>(out var wide) && wide >= 1 && Math.Truncate(wide) == wide;
    }
}

/// <summary>A malformed annotation found by <see cref="ErpAnnotations.ValidateAnnotationShapes"/>.</summary>
/// <param name="Path">JSON-Pointer-style path of the annotation inside the document.</param>
/// <param name="Value">The offending value (or the offending category for closed vocabularies).</param>
/// <param name="Reason">Human-readable explanation of the violation.</param>
public sealed record AnnotationIssue(string Path, string Value, string Reason);
