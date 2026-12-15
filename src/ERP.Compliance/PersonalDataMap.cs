using System.Text.Json.Nodes;
using ERP.SchemaRegistry;

namespace ERP.Compliance;

/// <summary>
/// One GDPR personal-data field discovered in a composed schema (TDS v3.0
/// sections 4.3 and 10.1): the data map artifact that feeds the record of
/// processing and the erasure flows.
/// </summary>
/// <param name="Module">The module owning the entity.</param>
/// <param name="Entity">The entity holding the field.</param>
/// <param name="Path">The instance path of the field inside a record, JSON-Pointer style without a leading slash, e.g. "email" or "homeAddress/street".</param>
/// <param name="Category">The GDPR category from x-erplight.personal-data: identifier, contact, sensitive or special-category.</param>
/// <param name="DataOwner">The owning role or team from x-erplight.data-owner, when annotated.</param>
/// <param name="RetentionClass">The retention class code from x-erplight.retention, when annotated.</param>
public sealed record PersonalDataEntry(
    string Module,
    string Entity,
    string Path,
    string Category,
    string? DataOwner,
    string? RetentionClass);

/// <summary>
/// The GDPR data map for one tenant (TDS v3.0 section 10.1): which fields
/// in which modules hold which categories of personal data. Generated from
/// the registered effective schemas; the host refreshes it when schemas
/// change.
/// </summary>
/// <param name="TenantId">The tenant the map was generated for, or null for a map across all tenants.</param>
/// <param name="GeneratedAtUtc">When the map was generated.</param>
/// <param name="Entries">The personal-data fields found, ordered by module, entity then path.</param>
public sealed record DataMapDocument(
    Guid? TenantId,
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<PersonalDataEntry> Entries)
{
    /// <summary>
    /// The entries grouped per (module, entity), ordered, for the
    /// record-of-processing view of the map.
    /// </summary>
    public IEnumerable<IGrouping<(string Module, string Entity), PersonalDataEntry>> ByEntity()
    {
        return Entries
            .GroupBy(e => (e.Module, e.Entity))
            .OrderBy(g => g.Key.Module, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Entity, StringComparer.Ordinal);
    }
}

/// <summary>
/// Builds personal-data entries from composed effective schemas by walking
/// the properties/items tree and reading x-erplight.personal-data,
/// x-erplight.data-owner and x-erplight.retention annotations (TDS v3.0
/// section 10.1: the data map is a build artifact derived from
/// annotations).
/// </summary>
public static class PersonalDataMapBuilder
{
    /// <summary>
    /// Walks one effective schema and returns its personal-data entries,
    /// ordered by path. Malformed annotations are refused loudly: the
    /// drift gate keeps registered schemas well-formed, so a malformed
    /// annotation here is a governance failure, not data noise.
    /// </summary>
    /// <exception cref="ArgumentException">Module or entity is blank, or a personal-data or retention annotation is malformed.</exception>
    public static IReadOnlyList<PersonalDataEntry> Build(string module, string entity, JsonObject schema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(entity);
        ArgumentNullException.ThrowIfNull(schema);

        var entries = new List<PersonalDataEntry>();
        WalkProperties(schema, string.Empty, module, entity, entries);
        entries.Sort(static (a, b) => string.CompareOrdinal(a.Path, b.Path));
        return entries;
    }

    private static void WalkProperties(
        JsonObject node,
        string path,
        string module,
        string entity,
        List<PersonalDataEntry> entries)
    {
        foreach (var (keyword, value) in node)
        {
            if (keyword == "properties" && value is JsonObject properties)
            {
                foreach (var (name, propertySchema) in properties)
                {
                    if (propertySchema is not JsonObject propertyObj)
                    {
                        continue;
                    }

                    var childPath = path.Length == 0 ? name : path + "/" + name;
                    AddIfAnnotated(propertyObj, childPath, module, entity, entries);
                    WalkProperties(propertyObj, childPath, module, entity, entries);
                }
            }
            else if (keyword == "items" && value is JsonObject items)
            {
                // Array items share the array's instance path: "phones/number"
                // addresses the number field of every element.
                WalkProperties(items, path, module, entity, entries);
            }
        }
    }

    private static void AddIfAnnotated(
        JsonObject propertySchema,
        string path,
        string module,
        string entity,
        List<PersonalDataEntry> entries)
    {
        if (!propertySchema.TryGetPropertyValue(ErpAnnotations.PersonalData, out var personalData)
            || personalData is null)
        {
            return;
        }

        var category = ReadCategory(personalData, path);

        string? dataOwner = null;
        if (propertySchema.TryGetPropertyValue(ErpAnnotations.DataOwner, out var ownerValue)
            && ownerValue is JsonValue owner
            && owner.TryGetValue<string>(out var ownerText))
        {
            dataOwner = ownerText;
        }

        string? retentionClass = null;
        if (propertySchema.TryGetPropertyValue(ErpAnnotations.Retention, out var retentionValue)
            && retentionValue is not null)
        {
            retentionClass = ReadRetentionClass(retentionValue, path);
        }

        entries.Add(new PersonalDataEntry(module, entity, path, category, dataOwner, retentionClass));
    }

    private static string ReadCategory(JsonNode personalData, string path)
    {
        if (personalData is not JsonObject obj
            || obj["category"] is not JsonValue categoryValue
            || !categoryValue.TryGetValue<string>(out var category)
            || !ErpAnnotations.PersonalDataCategories.Contains(category, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                "The personal-data annotation at '" + path + "' must be an object with a category of "
                + string.Join(", ", ErpAnnotations.PersonalDataCategories) + ".",
                nameof(personalData));
        }

        return category;
    }

    private static string ReadRetentionClass(JsonNode retention, string path)
    {
        // The retention annotation carries the class code directly (TDS
        // v3.0 section 4.3: a retention class code resolved by policy
        // tables).
        if (retention is JsonValue code
            && code.TryGetValue<string>(out var classCode)
            && !string.IsNullOrWhiteSpace(classCode))
        {
            return classCode;
        }

        // Tolerate the object form used by the other category annotations so
        // a consistent overlay style still resolves.
        if (retention is JsonObject obj
            && obj["class"] is JsonValue objCode
            && objCode.TryGetValue<string>(out var objClass)
            && !string.IsNullOrWhiteSpace(objClass))
        {
            return objClass;
        }

        throw new ArgumentException(
            "The retention annotation at '" + path + "' must be a non-empty retention class code.",
            nameof(retention));
    }
}
