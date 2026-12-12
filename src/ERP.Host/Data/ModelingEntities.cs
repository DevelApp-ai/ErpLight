namespace ERP.Host.Data;

/// <summary>
/// One taxonomy.category row (TDS v3.0 section 6.4, milestone M16): a
/// category node in a per-tenant category tree. The path is the ltree
/// materialized path root first, maintained by the taxonomy service on
/// every add; UsageCount tracks how many entities still reference the
/// category so the retire-with-usage-check can refuse.
/// </summary>
public class TaxonomyCategory
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The parent category, null at the root.</summary>
    public Guid? ParentId { get; set; }

    /// <summary>The display name, unique under its parent within the tenant.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>True when the category refuses new children (approval-gated unsealing).</summary>
    public bool Sealed { get; set; }

    /// <summary>The owning tenant, null for shared category trees.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>The ltree materialized path, root first.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>How many entities still reference the category.</summary>
    public int UsageCount { get; set; }
}

/// <summary>
/// One party.relationship_type row (TDS v3.0 section 6.3, milestone M16):
/// registry data for a relationship type: the code, the inverse code for
/// asymmetric types (parent-of -> child-of), and the optional cardinality
/// maximum per party.
/// </summary>
public class PartyRelationshipType
{
    /// <summary>The type code, e.g. "parent-of".</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>The inverse type code; null means symmetric.</summary>
    public string? InverseCode { get; set; }

    /// <summary>The maximum number of relationships of the type one party may hold; null means unlimited.</summary>
    public int? MaxCardinality { get; set; }
}

/// <summary>
/// One party.relationship row (TDS v3.0 section 6.3, milestone M16): a
/// temporal peer-to-peer relationship between two parties. Overlapping
/// duplicates per type are refused by the service in-process; the
/// PostgreSQL tstzrange exclusion constraint that mirrors the rule on the
/// storage side is a DB-scale item verified on the Z-13 rig.
/// </summary>
public class PartyRelationship
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The source party.</summary>
    public Guid FromPartyRef { get; set; }

    /// <summary>The target party.</summary>
    public Guid ToPartyRef { get; set; }

    /// <summary>The relationship type code from the registry.</summary>
    public string TypeCode { get; set; } = string.Empty;

    /// <summary>The first effective day.</summary>
    public DateOnly ValidFrom { get; set; }

    /// <summary>The last effective day; null means open-ended.</summary>
    public DateOnly? ValidTo { get; set; }

    /// <summary>Type-specific attributes, stored as jsonb.</summary>
    public string? AttributesJson { get; set; }

    /// <summary>UTC creation time.</summary>
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// One party.contact_mechanism row (TDS v3.0 section 6.6, milestone M16):
/// a party's email, phone, address, social or postal-box channel. Contact
/// mechanisms are personally addressable, so they live in their own table,
/// never inline JSONB.
/// </summary>
public class PartyContactMechanism
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The owning party.</summary>
    public Guid PartyRef { get; set; }

    /// <summary>The mechanism type code (email, phone, address, social, postal-box, overlay types).</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>The mechanism value (address, number, handle).</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>True when this is the party's primary mechanism of the type.</summary>
    public bool IsPrimary { get; set; }

    /// <summary>The consent basis, e.g. a GDPR lawful basis; null means no consent recorded.</summary>
    public string? ConsentBasis { get; set; }

    /// <summary>The day consent was granted; null when unrecorded.</summary>
    public DateOnly? ConsentGrantedOn { get; set; }

    /// <summary>Where the consent was captured, e.g. a form or import.</summary>
    public string? ConsentSource { get; set; }

    /// <summary>UTC creation time.</summary>
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// One ownership.owner row (TDS v3.0 section 6.8, milestone M16): the
/// registry of data owners that owner ids in x-erplight.data-owner
/// annotations resolve to.
/// </summary>
public class OwnershipOwnerEntry
{
    /// <summary>The owner id used by annotations, e.g. "party.service".</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>The owner role, e.g. "service owner".</summary>
    public string Role { get; set; } = string.Empty;

    /// <summary>The owning team; null when not team-owned.</summary>
    public string? Team { get; set; }
}

/// <summary>
/// One ownership.derivation row (TDS v3.0 section 6.8, milestone M16): a
/// registered derivation: one source-of-truth field and the derived copies
/// that must follow it. Target paths are stored as a jsonb array.
/// </summary>
public class OwnershipDerivationEntry
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The owning field, e.g. "party.legalName".</summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>The derived copies' paths, a jsonb array of strings.</summary>
    public string TargetPathsJson { get; set; } = "[]";

    /// <summary>A named transform applied host-side; null means identity copy.</summary>
    public string? Transform { get; set; }

    /// <summary>The registry entry version; schema-versioning rules apply.</summary>
    public string? Version { get; set; }
}

/// <summary>
/// One status.transition row (TDS v3.0 section 6.5, milestone M16): one
/// row of a registered transition table for one (module, entity) status
/// machine. Side-effect event keys are stored as a jsonb array.
/// </summary>
public class StatusTransitionRow
{
    /// <summary>Surrogate key.</summary>
    public int Id { get; set; }

    /// <summary>The owning plugin module id.</summary>
    public string Module { get; set; } = string.Empty;

    /// <summary>The entity whose statuses the machine governs.</summary>
    public string Entity { get; set; } = string.Empty;

    /// <summary>The source status.</summary>
    public string FromStatus { get; set; } = string.Empty;

    /// <summary>The target status.</summary>
    public string ToStatus { get; set; } = string.Empty;

    /// <summary>The named guard rule; null means unconditional.</summary>
    public string? Guard { get; set; }

    /// <summary>The outbox event keys emitted on the transition, a jsonb array; null means none.</summary>
    public string? SideEffectsJson { get; set; }
}

/// <summary>
/// One legal.contract row (TDS v3.0 section 6.9, milestone M16): a
/// contract with a validity period and the auto-renewal rule. Obligation
/// monitoring runs as Elsa workflows in M17.
/// </summary>
public class LegalContract
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The relationship the contract governs; null for standalone contracts.</summary>
    public Guid? RelationshipRef { get; set; }

    /// <summary>The schema reference of the contract's term document; null when free-form.</summary>
    public string? TermSchemaRef { get; set; }

    /// <summary>The first valid day.</summary>
    public DateOnly ValidFrom { get; set; }

    /// <summary>The last valid day; null means open-ended.</summary>
    public DateOnly? ValidTo { get; set; }

    /// <summary>True when the contract renews itself by rule.</summary>
    public bool AutoRenew { get; set; }

    /// <summary>How many days before expiry the renewal decision must be made; null means no notice window.</summary>
    public int? RenewalNoticeDays { get; set; }

    /// <summary>UTC creation time.</summary>
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// One legal.obligation row (TDS v3.0 section 6.9, milestone M16): an
/// obligation register entry belonging to a contract.
/// </summary>
public class LegalObligation
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The contract the obligation belongs to.</summary>
    public Guid ContractRef { get; set; }

    /// <summary>The obligation type code.</summary>
    public string ObligationType { get; set; } = string.Empty;

    /// <summary>The due day, when already computed; null when the named rule computes it.</summary>
    public DateOnly? DueOn { get; set; }

    /// <summary>A named due rule the host evaluates, e.g. net-30 from delivery.</summary>
    public string? DueRule { get; set; }

    /// <summary>The obligation status; "open" by default.</summary>
    public string Status { get; set; } = "open";

    /// <summary>UTC creation time.</summary>
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// One rules.decision_table row (TDS v3.0 section 6.7, milestone M17): a
/// versioned decision table stored as registry data. The full table
/// definition is the jsonb DefinitionJson document; Code, Version,
/// TenantId and IsPublished mirror the definition's identity so the
/// effective-table overlay resolves without parsing every document.
/// </summary>
public class DecisionTableRow
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The table code, e.g. "Manufacturing Setup Matrix".</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>The registry version of this row.</summary>
    public int Version { get; set; }

    /// <summary>The tenant the version belongs to; null means the shared base table.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>True when the version is published and therefore active.</summary>
    public bool IsPublished { get; set; }

    /// <summary>The full serialized decision table document.</summary>
    public string DefinitionJson { get; set; } = string.Empty;

    /// <summary>UTC creation time.</summary>
    public DateTime CreatedAtUtc { get; set; }
}
