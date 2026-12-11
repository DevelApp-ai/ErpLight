using ERP.SchemaRegistry;

namespace ERP.Host.Data;

/// <summary>The lifecycle status of a registered schema document.</summary>
public enum SchemaEntryStatus
{
    /// <summary>Registered but not yet serving; can be activated.</summary>
    Draft = 0,

    /// <summary>Serving: composition and the write path use this version.</summary>
    Active = 1,

    /// <summary>Retired: kept for history; no new composition or validation.</summary>
    Deprecated = 2,
}

/// <summary>
/// One schema.registry catalog row (TDS v3.0 section 4.3, milestone M15):
/// a single schema document for one (module, entity, layer, version). The
/// JSON document is stored verbatim as registered; the checksum pins the
/// exact content so copies (benchmark references, documentation) can be
/// verified against the registry.
/// </summary>
public class SchemaRegistryEntry
{
    /// <summary>Surrogate key.</summary>
    public int Id { get; set; }

    /// <summary>The owning plugin module id (matches IModuleBase.ModuleId).</summary>
    public string Module { get; set; } = string.Empty;

    /// <summary>The entity the schema describes, e.g. "Product".</summary>
    public string Entity { get; set; } = string.Empty;

    /// <summary>The layer this document lives in (core, industry, company, user).</summary>
    public SchemaLayer Layer { get; set; }

    /// <summary>The semantic document version, e.g. "1.0.0" or "1.2.0-industry".</summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>The schema document, stored exactly as registered.</summary>
    public string SchemaJson { get; set; } = string.Empty;

    /// <summary>The lifecycle status of this document.</summary>
    public SchemaEntryStatus Status { get; set; } = SchemaEntryStatus.Draft;

    /// <summary>SHA-256 over SchemaJson, uppercase hex; pins the exact content.</summary>
    public string Checksum { get; set; } = string.Empty;

    /// <summary>UTC registration time.</summary>
    public DateTime CreatedAtUtc { get; set; }
}
