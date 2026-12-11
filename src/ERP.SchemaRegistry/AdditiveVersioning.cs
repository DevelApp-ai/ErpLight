using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ERP.SchemaRegistry;

/// <summary>Lifecycle status of a registered schema version (TDS v3.0 section 4.3).</summary>
public enum SchemaStatus
{
    /// <summary>Registered, not yet activated for any tenant.</summary>
    Draft,

    /// <summary>Serving as an effective-schema input.</summary>
    Active,

    /// <summary>Superseded; still readable during the dual-read migration window.</summary>
    Deprecated
}

/// <summary>The semver bump a schema change requires (TDS v3.0 section 4.3).</summary>
public enum VersionBump
{
    /// <summary>No change to the contract (annotation-only edits stay patch-level).</summary>
    Patch = 0,

    /// <summary>Additive changes: new properties, new requirements, new constraints.</summary>
    Minor = 1,

    /// <summary>Incompatible changes: removals and retypes, which need deprecation records.</summary>
    Major = 2
}

/// <summary>Semver version of a registered schema.</summary>
/// <param name="Major">Incompatible changes.</param>
/// <param name="Minor">Additive changes.</param>
/// <param name="Patch">Annotation-only changes.</param>
public sealed partial record SchemaVersion(int Major, int Minor, int Patch) : IComparable<SchemaVersion>
{
    [GeneratedRegex(@"^(\d+)\.(\d+)\.(\d+)$")]
    private static partial Regex VersionPattern();

    public static SchemaVersion Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var match = VersionPattern().Match(text.Trim());
        if (!match.Success)
        {
            throw new FormatException($"'{text}' is not a valid schema version (expected Major.Minor.Patch).");
        }

        return new SchemaVersion(
            int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture));
    }

    public int CompareTo(SchemaVersion? other)
    {
        ArgumentNullException.ThrowIfNull(other);

        // Arrange: compare major, then minor, then patch.
        var major = Major.CompareTo(other.Major);
        if (major != 0)
        {
            return major;
        }

        var minor = Minor.CompareTo(other.Minor);
        if (minor != 0)
        {
            return minor;
        }

        return Patch.CompareTo(other.Patch);
    }

    public override string ToString()
    {
        return $"{Major}.{Minor}.{Patch}";
    }
}

/// <summary>
/// A deprecation record for a removed or retyped property (TDS v3.0 sections
/// 4.3 and 11): removals inside a major version must be documented and
/// dual-read migration must be planned for stored data_schema_ver values.
/// </summary>
/// <param name="PropertyPath">The removed or retyped property name.</param>
/// <param name="Note">What replaced it and how stored rows migrate.</param>
public sealed record DeprecationRecord(string PropertyPath, string Note);

/// <summary>One rule violation found while validating a version bump.</summary>
/// <param name="PropertyName">The property the issue concerns (empty for document-level issues).</param>
/// <param name="Reason">Human-readable explanation.</param>
public sealed record VersioningIssue(string PropertyName, string Reason);

/// <summary>
/// What changed between two entity schema versions, computed by
/// <see cref="AdditiveVersioning.Analyze"/>. Only properties and requirements
/// participate: annotations are carried additively and never gate the bump.
/// </summary>
/// <param name="AddedProperties">Properties present only in the new schema.</param>
/// <param name="RemovedProperties">Properties present only in the old schema (incompatible).</param>
/// <param name="RetypedProperties">Properties whose type set changed (incompatible).</param>
/// <param name="NewlyRequiredProperties">Properties that became required (additive tightening).</param>
public sealed record VersioningAnalysis(
    IReadOnlyList<string> AddedProperties,
    IReadOnlyList<string> RemovedProperties,
    IReadOnlyList<string> RetypedProperties,
    IReadOnlyList<string> NewlyRequiredProperties)
{
    /// <summary>Additive changes only: no removals and no retypes.</summary>
    public bool IsAdditive => RemovedProperties.Count == 0 && RetypedProperties.Count == 0;

    /// <summary>The minimum bump the change requires.</summary>
    public VersionBump RequiredBump =>
        !IsAdditive ? VersionBump.Major
        : AddedProperties.Count > 0 || NewlyRequiredProperties.Count > 0 ? VersionBump.Minor
        : VersionBump.Patch;
}

/// <summary>
/// Additive-only evolution rules for the schema registry (TDS v3.0 sections
/// 4.3 and 11): within a major version schemas only grow or tighten;
/// removals and retypes require a major bump plus a deprecation record for
/// each affected property.
/// </summary>
public static class AdditiveVersioning
{
    /// <summary>
    /// Compares two entity schema documents and classifies the differences.
    /// Both schemas use the entity shape (top-level properties and required).
    /// </summary>
    public static VersioningAnalysis Analyze(JsonObject previous, JsonObject next)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(next);

        var previousProperties = PropertyNames(previous);
        var nextProperties = PropertyNames(next);

        var added = nextProperties.Where(name => !previousProperties.Contains(name, StringComparer.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal).ToList();
        var removed = previousProperties.Where(name => !nextProperties.Contains(name, StringComparer.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal).ToList();

        var retyped = previousProperties.Intersect(nextProperties, StringComparer.Ordinal)
            .Where(name => !SchemaNodes.ValueEquals(
                Property(previous, name)?["type"],
                Property(next, name)?["type"]))
            .OrderBy(name => name, StringComparer.Ordinal).ToList();

        var previousRequired = RequiredNames(previous);
        var newlyRequired = RequiredNames(next)
            .Where(name => !previousRequired.Contains(name, StringComparer.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal).ToList();

        return new VersioningAnalysis(added, removed, retyped, newlyRequired);
    }

    /// <summary>
    /// Validates that the version bump matches the analysis and that every
    /// removal or retype carries a deprecation record.
    /// </summary>
    /// <param name="previousVersion">The version being superseded.</param>
    /// <param name="nextVersion">The version being registered.</param>
    /// <param name="analysis">The diff between the two schema documents.</param>
    /// <param name="deprecations">The deprecation records submitted with the new version.</param>
    /// <returns>Empty when the bump is legal; one issue per violation otherwise.</returns>
    public static IReadOnlyList<VersioningIssue> ValidateBump(
        SchemaVersion previousVersion,
        SchemaVersion nextVersion,
        VersioningAnalysis analysis,
        IReadOnlyList<DeprecationRecord> deprecations)
    {
        ArgumentNullException.ThrowIfNull(previousVersion);
        ArgumentNullException.ThrowIfNull(nextVersion);
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(deprecations);

        var issues = new List<VersioningIssue>();

        if (nextVersion.CompareTo(previousVersion) <= 0)
        {
            issues.Add(new VersioningIssue(string.Empty,
                $"version {nextVersion} must be greater than the existing {previousVersion}"));
            return issues;
        }

        // Arrange: incompatible changes need a major bump and deprecation records.
        if (!analysis.IsAdditive)
        {
            if (nextVersion.Major <= previousVersion.Major)
            {
                issues.Add(new VersioningIssue(string.Empty,
                    "removals or retypes require a major version bump"));
            }

            foreach (var name in analysis.RemovedProperties.Concat(analysis.RetypedProperties))
            {
                if (!deprecations.Any(record =>
                    string.Equals(record.PropertyPath, name, StringComparison.Ordinal)))
                {
                    issues.Add(new VersioningIssue(name,
                        "removed or retyped properties require a deprecation record"));
                }
            }

            return issues;
        }

        // Act: additive changes within the same major need at least a minor bump.
        if (nextVersion.Major == previousVersion.Major)
        {
            if (analysis.RequiredBump == VersionBump.Minor && nextVersion.Minor <= previousVersion.Minor)
            {
                issues.Add(new VersioningIssue(string.Empty,
                    "added properties or requirements require at least a minor version bump"));
            }
        }

        return issues;
    }

    private static IEnumerable<string> PropertyNames(JsonObject schema)
    {
        return (schema["properties"] as JsonObject ?? new JsonObject()).Select(entry => entry.Key);
    }

    private static JsonObject? Property(JsonObject schema, string name)
    {
        return (schema["properties"] as JsonObject)?[name] as JsonObject;
    }

    private static IReadOnlyList<string> RequiredNames(JsonObject schema)
    {
        return SchemaNodes.StringItems(schema["required"]);
    }
}
