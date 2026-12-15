namespace ERP.Host.Data;

/// <summary>
/// One compliance.retention_policy row (TDS v3.0 sections 4.3 and 10.1,
/// milestone M18): how long records of a retention class are kept and on
/// what legal basis. The x-erplight.retention annotations on schemas
/// resolve their class codes against this policy table.
/// </summary>
public class RetentionPolicyRow
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The retention class code, unique across the table.</summary>
    public string RetentionClass { get; set; } = string.Empty;

    /// <summary>The keep period in days; zero keeps records for their creation day.</summary>
    public int RetentionDays { get; set; }

    /// <summary>The legal basis of the keep period, e.g. "legal-obligation" or "contract".</summary>
    public string? LegalBasis { get; set; }

    /// <summary>A human-readable description for the compliance export.</summary>
    public string? Description { get; set; }
}

/// <summary>
/// One compliance.legal_hold row (TDS v3.0 section 10.1, milestone M18):
/// an erasure block on one (module, entity) surface. Erasure drills retain
/// every personal-data field of a held entity and record the hold as the
/// reason; releasing the hold lets later drills erase again.
/// </summary>
public class LegalHold
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The module owning the held entity.</summary>
    public string Module { get; set; } = string.Empty;

    /// <summary>The held entity.</summary>
    public string Entity { get; set; } = string.Empty;

    /// <summary>Why the data is held, e.g. "dispute with the subject".</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>The tenant the hold belongs to; null holds for all tenants.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>UTC placement time.</summary>
    public DateTime PlacedAtUtc { get; set; }

    /// <summary>UTC release time; null means the hold is active.</summary>
    public DateTime? ReleasedAtUtc { get; set; }
}

/// <summary>
/// One compliance.erasure_record row (TDS v3.0 section 10.1, milestone
/// M18): the outcome of one GDPR erasure drill for one data subject: the
/// executed plan, the per-entity results, and the completion state. The
/// plan and result documents are the audit-facing evidence of what the
/// drill did and why.
/// </summary>
public class ErasureRecord
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The erased subject, a party reference.</summary>
    public Guid SubjectRef { get; set; }

    /// <summary>The tenant the drill ran for; null ran for shared surfaces.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>The drill status; "completed" once the plan is fully processed.</summary>
    public string Status { get; set; } = "completed";

    /// <summary>The serialized erasure plan the drill executed, jsonb.</summary>
    public string PlanJson { get; set; } = string.Empty;

    /// <summary>The per-entity execution result document, jsonb.</summary>
    public string? ResultJson { get; set; }

    /// <summary>UTC time the drill was requested.</summary>
    public DateTime RequestedAtUtc { get; set; }

    /// <summary>UTC completion time; null while the drill is in flight.</summary>
    public DateTime? CompletedAtUtc { get; set; }
}

/// <summary>
/// One compliance.audit_entry row (TDS v3.0 sections 10.1-10.4, milestone
/// M18): one tenant-scoped audit fact with its retention class, so the
/// audit store itself obeys the retention policy tables. Regulation
/// evidence (NIS2 incident timelines, DORA audit density, AI Act
/// interaction logging in M24) builds on this store.
/// </summary>
public class AuditEntry
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the entry belongs to; null for shared surfaces.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>UTC time the audited fact occurred.</summary>
    public DateTime OccurredAtUtc { get; set; }

    /// <summary>Who or what acted, e.g. "gdpr-drill" or a user id.</summary>
    public string Actor { get; set; } = string.Empty;

    /// <summary>What happened, e.g. "erasure-drill".</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>The entity type the fact is about, e.g. "contactMechanism".</summary>
    public string EntityType { get; set; } = string.Empty;

    /// <summary>The record the fact is about, a logical cross-schema reference.</summary>
    public string EntityId { get; set; } = string.Empty;

    /// <summary>Extra fact detail, stored as jsonb; null when the fact is fully described by the fields.</summary>
    public string? PayloadJson { get; set; }

    /// <summary>The retention class governing this entry; null keeps the entry indefinitely.</summary>
    public string? RetentionClass { get; set; }
}
