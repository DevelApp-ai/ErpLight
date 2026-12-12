using System.Text.Json.Nodes;

namespace ERP.ModelingPrimitives;

/// <summary>
/// The record state dimension (TDS v3.0 section 6.5), modeled separately
/// from lifecycle status: records move draft -> active -> archived ->
/// purged on their own track, independent of domain status changes.
/// </summary>
public enum RecordState
{
    /// <summary>Not yet visible outside the editing session.</summary>
    Draft = 0,

    /// <summary>Live and in use.</summary>
    Active = 1,

    /// <summary>Kept for reference, excluded from active use.</summary>
    Archived = 2,

    /// <summary>Anonymized or removed per the retention policy.</summary>
    Purged = 3
}

/// <summary>
/// The data-quality status dimension (TDS v3.0 section 6.5): complete,
/// incomplete, or needs-review. Complete/incomplete is evaluated from the
/// schema; needs-review is set by users and the assistant.
/// </summary>
public enum DataQualityState
{
    /// <summary>All required fields are present.</summary>
    Complete = 0,

    /// <summary>Required fields are missing or empty.</summary>
    Incomplete = 1,

    /// <summary>Flagged for a human decision.</summary>
    NeedsReview = 2
}

/// <summary>The outcome of a schema-driven completeness evaluation.</summary>
/// <param name="IsComplete">True when nothing is missing.</param>
/// <param name="MissingPaths">RFC 6901-style pointers of the missing required fields, schema order.</param>
public sealed record CompletenessResult(bool IsComplete, IReadOnlyList<string> MissingPaths)
{
    /// <summary>A passing result with nothing missing.</summary>
    /// <returns>The complete result.</returns>
    public static CompletenessResult Complete() => new(true, Array.Empty<string>());
}

/// <summary>
/// Schema-driven completeness evaluation (TDS v3.0 section 6.5): walks the
/// effective schema's required members against the entity instance and
/// reports the missing ones as JSON-Pointer-style paths. The UI rolls
/// these pointers up per x-erplight.ui section for its completeness
/// hints, and the record state stays in sync with the same evaluation.
/// </summary>
public static class Completeness
{
    /// <summary>
    /// Evaluates an instance against its effective schema: a required
    /// member that is absent, null, or a blank string counts as missing;
    /// present nested objects are walked against their sub-schema's
    /// required members (absent objects are reported once at their own
    /// pointer, not recursed into).
    /// </summary>
    /// <param name="schema">The effective schema document.</param>
    /// <param name="instance">The entity instance.</param>
    /// <returns>The completeness result with the missing member paths.</returns>
    public static CompletenessResult Evaluate(JsonObject schema, JsonObject instance)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(instance);

        var missing = new List<string>();
        Walk(schema, instance, string.Empty, missing);
        return missing.Count == 0
            ? CompletenessResult.Complete()
            : new CompletenessResult(false, missing);
    }

    private static void Walk(JsonObject schema, JsonObject instance, string path, List<string> missing)
    {
        if (schema["required"] is not JsonArray required)
        {
            return;
        }

        foreach (var entry in required)
        {
            if (entry is not JsonValue nameValue || !nameValue.TryGetValue<string>(out var name)
                || string.IsNullOrEmpty(name))
            {
                continue;
            }

            var pointer = path.Length == 0 ? name : path + "/" + name;
            var value = instance[name];
            if (value is null
                || (value is JsonValue textValue
                    && textValue.TryGetValue<string>(out var text)
                    && string.IsNullOrWhiteSpace(text)))
            {
                missing.Add(pointer);
                continue;
            }

            if (value is JsonObject childInstance
                && schema["properties"] is JsonObject properties
                && properties[name] is JsonObject childSchema)
            {
                Walk(childSchema, childInstance, pointer, missing);
            }
        }
    }
}
