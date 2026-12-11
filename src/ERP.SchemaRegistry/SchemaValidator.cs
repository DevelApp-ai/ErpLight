using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace ERP.SchemaRegistry;

/// <summary>One draft 2020-12 validation violation (TDS v3.0 sections 4.4 and 13.1).</summary>
/// <param name="InstancePath">RFC 6901 JSON Pointer into the validated document, e.g. "/address/street"; "" for the document root.</param>
/// <param name="SchemaPath">JSON Pointer to the failing keyword inside the effective schema, e.g. "/properties/address/properties/street/type".</param>
/// <param name="Keyword">The draft 2020-12 keyword that failed, e.g. "type", "required", "minLength", "format".</param>
/// <param name="Message">The validator's human-readable failure message.</param>
public sealed record ValidationIssue(
    string InstancePath,
    string SchemaPath,
    string Keyword,
    string Message);

/// <summary>The result of validating one document against one effective schema.</summary>
/// <param name="IsValid">True when the document satisfies the effective schema.</param>
/// <param name="Issues">Every violation, in report order; empty when valid.</param>
public sealed record ValidationOutcome(
    bool IsValid,
    IReadOnlyList<ValidationIssue> Issues)
{
    /// <summary>The shared outcome of a passing validation.</summary>
    public static ValidationOutcome Valid { get; } = new(true, Array.Empty<ValidationIssue>());
}

/// <summary>
/// An effective schema compiled once and evaluated many times (TDS v3.0
/// section 4.4): the draft 2020-12 validation leg that the host write path
/// uses before the transaction, producing JSON-Pointer error paths for its
/// 422 responses. Compiled schemas are immutable and safe to share across
/// threads.
/// </summary>
public sealed class CompiledSchema
{
    private readonly JsonSchema schema;

    /// <summary>List output, the draft 2020-12 default where "format" stays an annotation.</summary>
    private static readonly EvaluationOptions ListOptions = new()
    {
        OutputFormat = OutputFormat.List
    };

    /// <summary>List output with "format" asserted (email, date-time, uuid, ...).</summary>
    private static readonly EvaluationOptions StrictListOptions = new()
    {
        OutputFormat = OutputFormat.List,
        RequireFormatValidation = true
    };

    internal CompiledSchema(JsonSchema schema)
    {
        this.schema = schema;
    }

    /// <summary>
    /// Validates one JSON document against the compiled effective schema.
    /// </summary>
    /// <param name="document">The document to validate; any JSON node kind is accepted.</param>
    /// <param name="requireFormatValidation">
    /// True to assert the "format" keyword instead of treating it as the
    /// draft 2020-12 default annotation. The host write path passes true for
    /// defense in depth; spec-conformance checks pass false.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public ValidationOutcome Validate(JsonNode document, bool requireFormatValidation = false)
    {
        ArgumentNullException.ThrowIfNull(document);

        var results = schema.Evaluate(
            JsonSerializer.SerializeToElement(document),
            requireFormatValidation ? StrictListOptions : ListOptions);

        if (results.IsValid)
        {
            return ValidationOutcome.Valid;
        }

        // List output flattens every failing node into Details. When Details
        // is empty the failure sits on the root result itself (a root keyword
        // such as "type" can fail directly), so fall back to it.
        var nodes = new List<EvaluationResults>();
        var details = results.Details;
        if (details is { Count: > 0 })
        {
            nodes.AddRange(details);
        }
        else
        {
            nodes.Add(results);
        }

        var issues = new List<ValidationIssue>();
        foreach (var node in nodes)
        {
            var errors = node.Errors;
            if (errors is not { Count: > 0 })
            {
                continue;
            }

            var instancePath = node.InstanceLocation.ToString();
            var evaluationPath = node.EvaluationPath.ToString();
            foreach (var (keyword, message) in errors)
            {
                // Error dictionaries are keyed by keyword on the schema node
                // (evaluationPath), so the failing keyword extends the pointer.
                var schemaPath = evaluationPath.Length == 0
                    ? "/" + keyword
                    : evaluationPath + "/" + keyword;
                issues.Add(new ValidationIssue(instancePath, schemaPath, keyword, message));
            }
        }

        return new ValidationOutcome(false, issues);
    }
}

/// <summary>
/// The draft 2020-12 validation pipeline entry point (TDS v3.0 sections 4.4
/// and 13.1). Wraps JsonSchema.Net 9.7.1, which fully implements draft
/// 2020-12, so ErpLight keeps its own surface: the write path speaks
/// JSON-Pointer paths and keywords, never library types.
/// </summary>
public static class SchemaValidator
{
    /// <summary>Compiles one effective schema for repeated evaluation.</summary>
    /// <param name="effectiveSchema">The effective schema from the composition engine or the registry.</param>
    /// <exception cref="ArgumentNullException"><paramref name="effectiveSchema"/> is null.</exception>
    public static CompiledSchema Compile(JsonObject effectiveSchema)
    {
        ArgumentNullException.ThrowIfNull(effectiveSchema);

        // A private registry keeps repeated compilation (of the same schema
        // or of updated versions) from tripping the global registry's
        // duplicate registration guard. References inside one effective
        // schema resolve against its own registry.
        var buildOptions = new BuildOptions
        {
            Dialect = Dialect.Draft202012,
            // Fully qualified because inside this package's namespace the
            // simple name SchemaRegistry resolves to ERP.SchemaRegistry.
            SchemaRegistry = new Json.Schema.SchemaRegistry()
        };

        var schema = JsonSchema.Build(
            JsonSerializer.SerializeToElement(effectiveSchema),
            buildOptions);

        return new CompiledSchema(schema);
    }

    /// <summary>
    /// Compiles an <see cref="EffectiveSchema"/> composition result. A
    /// composition that refused overlays must not be enforced, so conflicts
    /// throw instead of silently validating against a partial merge.
    /// </summary>
    /// <param name="effectiveSchema">The composition result to compile.</param>
    /// <exception cref="ArgumentNullException"><paramref name="effectiveSchema"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The composition has conflicts; resolve them or add audited justified overrides first.</exception>
    public static CompiledSchema Compile(EffectiveSchema effectiveSchema)
    {
        ArgumentNullException.ThrowIfNull(effectiveSchema);

        if (!effectiveSchema.IsValid)
        {
            throw new InvalidOperationException(
                "The composition has conflicts and must not be enforced. Resolve the conflicts or add audited justified overrides first.");
        }

        return Compile(effectiveSchema.Schema);
    }

    /// <summary>Validates one document against one effective schema without keeping a compiled form.</summary>
    /// <param name="document">The document to validate.</param>
    /// <param name="effectiveSchema">The effective schema to validate against.</param>
    /// <param name="requireFormatValidation">True to assert the "format" keyword.</param>
    public static ValidationOutcome Validate(
        JsonNode document,
        JsonObject effectiveSchema,
        bool requireFormatValidation = false)
    {
        ArgumentNullException.ThrowIfNull(effectiveSchema);

        return Compile(effectiveSchema).Validate(document, requireFormatValidation);
    }
}
