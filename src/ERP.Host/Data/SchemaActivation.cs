namespace ERP.Host.Data;

/// <summary>
/// One schema.activation row (TDS v3.0 section 4.3, milestone M15): the
/// overlay versions one tenant's entity is composed from. A null overlay
/// version means the layer contributes nothing and composition falls
/// through to the next layer (TDS v3.0 section 12: layers apply in order
/// core, industry, company, user).
/// </summary>
public class SchemaActivation
{
    /// <summary>Surrogate key.</summary>
    public int Id { get; set; }

    /// <summary>The tenant whose activation this is.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The owning plugin module id.</summary>
    public string Module { get; set; } = string.Empty;

    /// <summary>The entity being activated.</summary>
    public string Entity { get; set; } = string.Empty;

    /// <summary>The pinned industry overlay version, or null.</summary>
    public string? IndustryOverlayVersion { get; set; }

    /// <summary>The pinned company overlay version, or null.</summary>
    public string? CompanyOverlayVersion { get; set; }

    /// <summary>UTC time this activation was last changed.</summary>
    public DateTime UpdatedAtUtc { get; set; }
}
