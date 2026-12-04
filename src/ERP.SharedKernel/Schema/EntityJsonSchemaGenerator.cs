using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ERP.SharedKernel.Schema;

/// <summary>
/// Generates a JSON Schema (draft 2020-12) document from an EF Core model
/// (TDS v2.0 §4.3, R9, milestone M7). Every mapped entity type becomes a
/// definition in <c>$defs</c> (properties flattened across the inheritance
/// chain, so table-per-hierarchy subtypes carry their base properties), and
/// every entity set becomes a top-level array property referencing its
/// definition; entity sets are named as the camelCase entity type name. The
/// generated schema mirrors the constraints the EF model encodes — required
/// (NOT NULL, non-generated columns), max length, CLR type mappings with
/// formats, enum constraints and foreign-key annotations — so frontend
/// validation with json-subschema-form matches the database.
/// </summary>
public static class EntityJsonSchemaGenerator
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    /// <summary>
    /// Generates the module schema from an EF Core <see cref="IModel"/>.
    /// The model is only read (metadata), no database connection is made.
    /// </summary>
    /// <param name="module">The module name (e.g. "Party"). Used for the document title and id.</param>
    /// <param name="model">The EF Core model to reflect.</param>
    /// <returns>The JSON Schema document as a string.</returns>
    public static string Generate(string module, IModel model)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(model);

        var definitions = new JsonObject();
        var entitySets = new JsonObject();

        // Owned types (name contains '#') are folded into their owner's
        // definition; they do not get their own entity set.
        var entityTypes = model.GetEntityTypes()
            .Where(entityType => !entityType.Name.Contains('#'))
            .OrderBy(entityType => entityType.ClrType.Name, StringComparer.Ordinal);

        foreach (var entityType in entityTypes)
        {
            definitions[entityType.ClrType.Name] = CreateEntityDefinition(entityType);
            entitySets[ToCamelCase(entityType.ClrType.Name)] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject
                {
                    ["$ref"] = $"#/$defs/{entityType.ClrType.Name}"
                },
                ["description"] = $"Entity set for {entityType.ClrType.Name}."
            };
        }

        var schema = new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["$id"] = $"https://docs.erplight.org/schemas/{ToCamelCase(module)}.json",
            ["title"] = $"{module} module schema",
            ["description"] = "Generated from the module's EF Core model; mirrors the module's "
                + "database schema constraints (TDS v2.0 §4.3).",
            ["type"] = "object",
            ["properties"] = entitySets,
            ["$defs"] = definitions
        };

        return schema.ToJsonString(SerializerOptions);
    }

    private static JsonObject CreateEntityDefinition(IEntityType entityType)
    {
        var properties = new JsonObject();
        var required = new List<string>();

        // Foreign keys declared anywhere in the inheritance chain annotate the
        // scalar FK columns with the referenced entity.
        var foreignKeys = new Dictionary<string, string>();
        foreach (var type in InheritanceChain(entityType))
        {
            foreach (var foreignKey in type.GetDeclaredForeignKeys())
            {
                foreach (var property in foreignKey.Properties)
                {
                    foreignKeys[property.Name] = foreignKey.PrincipalEntityType.ClrType.Name;
                }
            }
        }

        foreach (var type in InheritanceChain(entityType))
        {
            foreach (var property in type.GetDeclaredProperties())
            {
                // Shadow properties (e.g. TPH discriminators) are infrastructure
                // columns, not data-entry fields.
                if (property.IsShadowProperty())
                {
                    continue;
                }

                var propertySchema = CreatePropertySchema(property);
                if (foreignKeys.TryGetValue(property.Name, out var principalEntity))
                {
                    propertySchema["description"] = $"Foreign key to {principalEntity}.";
                }

                properties[property.Name] = propertySchema;

                // Mirrors the database: NOT NULL columns without store generation
                // are required on input. Primary keys and store-generated values
                // stay optional so forms do not force clients to supply them.
                if (!property.IsNullable && !property.IsPrimaryKey()
                    && property.ValueGenerated == ValueGenerated.Never)
                {
                    required.Add(property.Name);
                }
            }
        }

        required.Sort(StringComparer.Ordinal);

        var definition = new JsonObject
        {
            ["title"] = entityType.ClrType.Name,
            ["type"] = "object"
        };
        if (entityType.BaseType != null)
        {
            definition["description"] = $"Specialization of {entityType.BaseType.ClrType.Name}.";
        }
        definition["properties"] = properties;
        if (required.Count > 0)
        {
            definition["required"] = new JsonArray(
                required.Select(name => (JsonNode?)name).ToArray());
        }

        return definition;
    }

    private static JsonObject CreatePropertySchema(IProperty property)
    {
        var schema = new JsonObject();
        var clrType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;

        if (clrType == typeof(string))
        {
            schema["type"] = "string";
            if (property.GetMaxLength() is int maxLength)
            {
                schema["maxLength"] = maxLength;
            }
        }
        else if (clrType.IsEnum)
        {
            schema["type"] = "string";
            schema["enum"] = new JsonArray(
                Enum.GetNames(clrType).Select(name => (JsonNode?)name).ToArray());
        }
        else if (clrType == typeof(int) || clrType == typeof(long) || clrType == typeof(short)
            || clrType == typeof(byte) || clrType == typeof(uint) || clrType == typeof(ulong)
            || clrType == typeof(ushort) || clrType == typeof(sbyte) || clrType == typeof(char))
        {
            schema["type"] = "integer";
        }
        else if (clrType == typeof(decimal) || clrType == typeof(double) || clrType == typeof(float))
        {
            schema["type"] = "number";
        }
        else if (clrType == typeof(bool))
        {
            schema["type"] = "boolean";
        }
        else if (clrType == typeof(DateTime) || clrType == typeof(DateTimeOffset))
        {
            schema["type"] = "string";
            schema["format"] = "date-time";
        }
        else if (clrType == typeof(DateOnly))
        {
            schema["type"] = "string";
            schema["format"] = "date";
        }
        else if (clrType == typeof(TimeOnly) || clrType == typeof(TimeSpan))
        {
            schema["type"] = "string";
            schema["format"] = "time";
        }
        else if (clrType == typeof(Guid))
        {
            schema["type"] = "string";
            schema["format"] = "uuid";
        }
        else if (clrType == typeof(byte[]))
        {
            schema["type"] = "string";
            schema["contentEncoding"] = "base64";
        }
        else
        {
            schema["type"] = "object";
            schema["description"] = $"Unmapped CLR type {clrType.Name}; validated as an opaque object.";
        }

        return schema;
    }

    /// <summary>
    /// The entity type and its base types, root first, so declared properties
    /// of the whole inheritance chain are covered (table-per-hierarchy).
    /// </summary>
    private static IEnumerable<IEntityType> InheritanceChain(IEntityType entityType)
    {
        var chain = new List<IEntityType>();
        for (var current = entityType; current != null; current = current.BaseType)
        {
            chain.Insert(0, current);
        }

        return chain;
    }

    private static string ToCamelCase(string value)
    {
        return value.Length == 0
            ? value
            : char.ToLowerInvariant(value[0]) + value[1..];
    }
}
