namespace ERP.SharedKernel.Contracts;

/// <summary>
/// Optional capability interface (TDS v2.0 §4.1/§4.3, R9, milestone M7).
/// A plugin module whose persistence layer is exposed to data entry
/// implements this to serve the JSON Schema describing its entity sets.
/// The schema is generated from the module's EF Core model
/// (<see cref="ERP.SharedKernel.Schema.EntityJsonSchemaGenerator"/>) and
/// mirrors the module's database schema constraints (required, max length,
/// types, enums, foreign-key references), so json-subschema-form data entry
/// (M11) validates against the same constraints the database enforces.
/// M9 serves the document at GET /api/{module}/schema and M10's Postmaster
/// schema gateway re-serves it at /schemas/{module}.json.
/// </summary>
public interface ISchemaProvider
{
    /// <summary>
    /// Gets the module name the schema describes; matches the plugin's
    /// module identifier (e.g. "Party", "Products", "Orders").
    /// </summary>
    string Module { get; }

    /// <summary>
    /// Gets the module's JSON Schema (draft 2020-12) document: one
    /// <c>$defs</c> entry per entity type and one array property per entity
    /// set. Implementations should cache the generated document.
    /// </summary>
    string GetSchema();
}
