using System.Text.Json.Nodes;

namespace ERP.SchemaRegistry;

/// <summary>
/// One schema document submitted to the drift gate, with the registry
/// identity the gate needs and cannot infer from the JSON alone.
/// </summary>
/// <param name="Module">The owning plugin module id.</param>
/// <param name="Entity">The entity the schema describes.</param>
/// <param name="Layer">The layer the document lives in.</param>
/// <param name="Version">The document version, strict Major.Minor.Patch.</param>
/// <param name="Schema">The schema document itself.</param>
/// <param name="Deprecations">
/// Deprecation records the document carries for removals and retypes
/// (TDS v3.0 section 11); empty for purely additive versions.
/// </param>
public sealed record RegisteredSchema(
    string Module,
    string Entity,
    SchemaLayer Layer,
    string Version,
    JsonObject Schema,
    IReadOnlyList<DeprecationRecord> Deprecations)
{
    /// <summary>Creates a registered schema without deprecation records.</summary>
    public RegisteredSchema(
        string module,
        string entity,
        SchemaLayer layer,
        string version,
        JsonObject schema)
        : this(module, entity, layer, version, schema, Array.Empty<DeprecationRecord>())
    {
    }
}

/// <summary>One drift-gate rule violation (TDS v3.0 section 11).</summary>
/// <param name="Code">The rule that fired, e.g. "missing-personal-data-annotation".</param>
/// <param name="Document">The offending document as "module.entity layer version".</param>
/// <param name="TargetPath">The schema-relative pointer the finding concerns.</param>
/// <param name="Message">Human-readable explanation.</param>
public sealed record DriftFinding(string Code, string Document, string TargetPath, string Message);

/// <summary>
/// The CI drift gate (TDS v3.0 section 11, milestone M15): the guard-test
/// half of the registry's structural rules. Every hard invariant the TDS
/// names for schema documents is checked here so CI can fail a change that
/// violates one: annotation shapes and presence (owner on every L0/L1
/// field, personal-data annotations on known personal-data fields), no
/// unregistered $ref, a cycle-free $ref graph, and additive-only evolution
/// between consecutive versions of the same (module, entity, layer) with
/// deprecation records for incompatible bumps. The regeneration check for
/// generated L0/L1 schemas (byte-identical --check mode, org decision #26)
/// belongs to the generation pipeline and lands with it.
/// </summary>
public static class SchemaDriftGate
{
    /// <summary>
    /// The default curated list of property names that always carry
    /// personal data; callers can pass their own list to Check.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultPersonalDataFields = new[]
    {
        "email", "phone", "mobilePhone", "nationalId", "passportNumber",
        "birthDate", "bankAccount", "iban", "taxId", "homeAddress"
    };

    /// <summary>
    /// Checks the document set against every drift-gate rule and returns
    /// one finding per violation; empty means the set is drift-free.
    /// </summary>
    public static IReadOnlyList<DriftFinding> Check(
        IReadOnlyList<RegisteredSchema> schemas,
        IReadOnlyList<string>? knownPersonalDataFields = null)
    {
        ArgumentNullException.ThrowIfNull(schemas);

        var personalDataFields = knownPersonalDataFields ?? DefaultPersonalDataFields;
        var findings = new List<DriftFinding>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var registered in schemas)
        {
            if (IdOf(registered.Schema) is string id)
            {
                ids.Add(id);
            }
        }

        foreach (var registered in schemas)
        {
            CheckDocument(registered, personalDataFields, ids, findings);
        }

        CheckRefCycles(schemas, ids, findings);
        CheckEvolution(schemas, findings);
        return findings;
    }

    private static void CheckDocument(
        RegisteredSchema registered,
        IReadOnlyList<string> personalDataFields,
        HashSet<string> registeredIds,
        List<DriftFinding> findings)
    {
        var document = Describe(registered);

        // Structural annotation shapes (the PR 1/4 vocabulary rules).
        foreach (var issue in ErpAnnotations.ValidateAnnotationShapes(registered.Schema))
        {
            findings.Add(new DriftFinding(
                "malformed-annotation", document, issue.Path,
                $"annotation violates the x-erplight vocabulary: {issue.Reason}"));
        }

        // Presence rules need the layer, which only the gate knows.
        var ownerRequired = registered.Layer is SchemaLayer.Core or SchemaLayer.Industry;
        foreach (var (pointer, name, propertySchema) in WalkProperties(registered.Schema, string.Empty))
        {
            if (personalDataFields.Contains(name, StringComparer.Ordinal)
                && !propertySchema.ContainsKey(ErpAnnotations.PersonalData))
            {
                findings.Add(new DriftFinding(
                    "missing-personal-data-annotation", document, pointer,
                    $"property '{name}' carries personal data but has no {ErpAnnotations.PersonalData} annotation"));
            }

            if (ownerRequired && !propertySchema.ContainsKey(ErpAnnotations.DataOwner))
            {
                findings.Add(new DriftFinding(
                    "missing-data-owner", document, pointer,
                    $"L{(int)registered.Layer} field '{name}' has no {ErpAnnotations.DataOwner} annotation"));
            }
        }

        // Cross-document refs must target a registered $id.
        foreach (var (pointer, reference) in WalkRefs(registered.Schema, string.Empty))
        {
            if (reference.StartsWith("#", StringComparison.Ordinal))
            {
                continue;
            }

            if (!registeredIds.Contains(reference))
            {
                findings.Add(new DriftFinding(
                    "unregistered-ref", document, pointer,
                    $"$ref '{reference}' does not resolve to any registered $id"));
            }
        }
    }

    /// <summary>The $id of a schema document, or null when absent or not a string.</summary>
    /// <summary>Detects cycles in the cross-document $ref graph.</summary>
    private static void CheckRefCycles(
        IReadOnlyList<RegisteredSchema> schemas,
        HashSet<string> registeredIds,
        List<DriftFinding> findings)
    {
        // Build the id -> referenced-ids graph from the document set.
        var edges = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var registered in schemas)
        {
            if (IdOf(registered.Schema) is not string id)
            {
                continue;
            }

            var targets = new List<string>();
            foreach (var (_, reference) in WalkRefs(registered.Schema, string.Empty))
            {
                if (!reference.StartsWith("#", StringComparison.Ordinal) && registeredIds.Contains(reference))
                {
                    targets.Add(reference);
                }
            }

            edges[id] = targets;
        }

        // Depth-first search with a path stack; a back edge is a cycle.
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        var path = new List<string>();
        var reported = new HashSet<string>(StringComparer.Ordinal);
        void Visit(string id)
        {
            state[id] = 1;
            path.Add(id);
            foreach (var target in edges[id])
            {
                if (state.TryGetValue(target, out var targetState))
                {
                    if (targetState == 1)
                    {
                        var cycle = string.Join(" -> ", path.Concat(new[] { target }));
                        if (reported.Add(cycle))
                        {
                            findings.Add(new DriftFinding(
                                "ref-cycle", id, "$ref",
                                $"$ref graph has a cycle: {cycle}"));
                        }
                    }
                }
                else if (edges.ContainsKey(target))
                {
                    Visit(target);
                }
            }

            path.RemoveAt(path.Count - 1);
            state[id] = 2;
        }

        foreach (var id in edges.Keys)
        {
            if (!state.ContainsKey(id))
            {
                Visit(id);
            }
        }
    }

    /// <summary>Additive-only evolution between consecutive versions (TDS v3.0 section 11).</summary>
    private static void CheckEvolution(IReadOnlyList<RegisteredSchema> schemas, List<DriftFinding> findings)
    {
        var groups = schemas
            .GroupBy(registered => (registered.Module, registered.Entity, registered.Layer))
            .Select(group => group.OrderBy(registered => registered.Version, SchemaVersionOrder.Instance).ToList());

        foreach (var versions in groups)
        {
            for (var index = 1; index < versions.Count; index++)
            {
                var previous = versions[index - 1];
                var next = versions[index];

                SchemaVersion previousVersion;
                SchemaVersion nextVersion;
                try
                {
                    previousVersion = SchemaVersion.Parse(previous.Version);
                    nextVersion = SchemaVersion.Parse(next.Version);
                }
                catch (FormatException ex)
                {
                    findings.Add(new DriftFinding(
                        "invalid-version", Describe(next), string.Empty,
                        $"version is not strict Major.Minor.Patch: {ex.Message}"));
                    continue;
                }

                var analysis = AdditiveVersioning.Analyze(previous.Schema, next.Schema);
                foreach (var issue in AdditiveVersioning.ValidateBump(
                    previousVersion, nextVersion, analysis, next.Deprecations))
                {
                    findings.Add(new DriftFinding(
                        "invalid-version-bump", Describe(next),
                        issue.PropertyName.Length == 0 ? string.Empty : $"properties/{issue.PropertyName}",
                        issue.Reason));
                }
            }
        }
    }

    private static string Describe(RegisteredSchema registered)
        => $"{registered.Module}.{registered.Entity} {registered.Layer} {registered.Version}";

    /// <summary>The $id of a schema document, or null when absent or not a string.</summary>
    private static string? IdOf(JsonObject schema)
        => schema["$id"] is JsonValue value && value.TryGetValue<string>(out var id) ? id : null;

    /// <summary>Ordering by parsed schema version; malformed versions sort last.</summary>
    private sealed class SchemaVersionOrder : IComparer<string>
    {
        public static readonly SchemaVersionOrder Instance = new();

        public int Compare(string? left, string? right)
        {
            var leftVersion = TryParse(left);
            var rightVersion = TryParse(right);
            if (leftVersion is null && rightVersion is null) return string.CompareOrdinal(left, right);
            if (leftVersion is null) return 1;
            if (rightVersion is null) return -1;
            return leftVersion.CompareTo(rightVersion);
        }

        private static SchemaVersion? TryParse(string? text)
        {
            try
            {
                return text is null ? null : SchemaVersion.Parse(text);
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }

    /// <summary>Walks every property subschema with its schema-relative pointer.</summary>
    private static IEnumerable<(string Pointer, string Name, JsonObject PropertySchema)> WalkProperties(
        JsonNode? node,
        string pointer)
    {
        if (node is not JsonObject schema)
        {
            yield break;
        }

        if (schema["properties"] is JsonObject properties)
        {
            foreach (var (name, child) in properties)
            {
                if (child is not JsonObject propertySchema)
                {
                    continue;
                }

                var childPointer = Combine(pointer, "properties/" + name);
                yield return (childPointer, name, propertySchema);
                foreach (var nested in WalkProperties(propertySchema, childPointer))
                {
                    yield return nested;
                }
            }
        }

        if (schema["items"] is JsonObject items)
        {
            foreach (var nested in WalkProperties(items, Combine(pointer, "items")))
            {
                yield return nested;
            }
        }
    }

    /// <summary>Walks every $ref value in the document with its schema-relative pointer.</summary>
    private static IEnumerable<(string Pointer, string Reference)> WalkRefs(JsonNode? node, string pointer)
    {
        switch (node)
        {
            case JsonObject schema:
                foreach (var (keyword, child) in schema)
                {
                    if (keyword == "$ref" && child is JsonValue refValue
                        && refValue.TryGetValue<string>(out var reference))
                    {
                        yield return (Combine(pointer, "$ref"), reference);
                    }

                    foreach (var nested in WalkRefs(child, Combine(pointer, keyword)))
                    {
                        yield return nested;
                    }
                }

                break;

            case JsonArray array:
                for (var index = 0; index < array.Count; index++)
                {
                    foreach (var nested in WalkRefs(array[index], Combine(pointer, index.ToString())))
                    {
                        yield return nested;
                    }
                }

                break;
        }
    }

    /// <summary>Joins a schema-relative pointer with a segment, without a leading slash.</summary>
    private static string Combine(string pointer, string segment)
        => pointer.Length == 0 ? segment : pointer + "/" + segment;
}
