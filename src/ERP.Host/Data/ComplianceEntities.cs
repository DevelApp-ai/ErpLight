namespace ERP.Host.Data;

/// <summary>
/// One compliance.retention_policy row (TDS v3.0 sections 4.3 and 10.1,
/// milestone M18): how long records of a retention class are kept, and
/// on what legal basis. The class codes are carried by
/// x-erplight.retention annotations; the retention clock resolves them
/// through this table.
/// </summary>
public class RetentionPolicyRow
{
    /// <summary>The retention class code; the primary key.</summary>
    public string RetentionClass { get; set; } = string.Empty;

    /// <summary>The keep period in days; zero keeps the record for the day it was created.</summary>
    public int RetentionDays { get; set; }

    /// <summary>The legal basis for the keep period, e.g. "legal-obligation" or "contract".</summary>
    public string? LegalBasis { get; set; }

    /// <summary>A human-readable description for the compliance export.</summary>
    public string? Description { get; set; }

    /// <summary>UTC time of the last update.</summary>
    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>
/// One compliance.legal_hold row (TDS v3.0 section 10.1, milestone M18):
/// erasure is blocked for every personal-data field of one entity, with
/// the reason recorded. A tenant-scoped hold only blocks erasure for
/// that tenant; a hold without a tenant blocks erasure for every
/// tenant.
/// </summary>
public class LegalHoldRow
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The module whose entity is under hold.</summary>
    public string Module { get; set; } = string.Empty;

    /// <summary>The entity under hold.</summary>
    public string Entity { get; set; } = string.Empty;

    /// <summary>The tenant the hold is scoped to; null blocks erasure for every tenant.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>Why the data must be kept, recorded in the audit trail.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>UTC creation time.</summary>
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// One compliance.erasure_request row (TDS v3.0 section 10.1, milestone
/// M18): the record of one executed erasure drill: who requested it,
/// the full plan as executed (including the legal-hold retains), and
/// the executed and retained step counts. The plan document doubles as
/// the evidence for the regulator export.
/// </summary>
public class ErasureRequestRow
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The erased data subject (the party reference).</summary>
    public Guid PartyRef { get; set; }

    /// <summary>The tenant the subject belongs to, or null.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>Who requested the erasure, recorded as the audit actor.</summary>
    public string RequestedBy { get; set; } = string.Empty;

    /// <summary>The requester's reason, e.g. "GDPR Article 17 request".</summary>
    public string? Reason { get; set; }

    /// <summary>The request status; "completed" once the drill has run.</summary>
    public string Status { get; set; } = "completed";

    /// <summary>The full erasure plan as executed, stored as jsonb.</summary>
    public string PlanJson { get; set; } = "{}";

    /// <summary>How many plan steps executed (anonymized, tombstoned or deleted).</summary>
    public int ExecutedSteps { get; set; }

    /// <summary>How many plan steps a legal hold retained.</summary>
    public int RetainedSteps { get; set; }

    /// <summary>UTC time the request was recorded.</summary>
    public DateTime RequestedAtUtc { get; set; }

    /// <summary>UTC time the drill completed.</summary>
    public DateTime CompletedAtUtc { get; set; }
}

/// <summary>
/// One compliance.audit_entry row (TDS v3.0 sections 10.1 and 10.4,
/// milestone M18): the tenant-scoped audit store. Every compliance
/// action (erasure steps, legal holds, later incident and AI register
/// writes) lands here with actor, action, entity and payload, and a
/// retention class so the audit trail itself obeys the retention
/// policy.
/// </summary>
public class AuditEntryRow
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the entry belongs to; null for host-level actions.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>Who performed the action, e.g. a user or service principal.</summary>
    public string Actor { get; set; } = string.Empty;

    /// <summary>The action code, e.g. "erasure-anonymize" or "subject-erased".</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>The module owning the affected entity.</summary>
    public string Module { get; set; } = string.Empty;

    /// <summary>The affected entity.</summary>
    public string Entity { get; set; } = string.Empty;

    /// <summary>The affected record, a logical cross-schema reference.</summary>
    public Guid? RecordId { get; set; }

    /// <summary>The action payload, stored as jsonb.</summary>
    public string? PayloadJson { get; set; }

    /// <summary>The retention class governing this audit entry.</summary>
    public string? RetentionClass { get; set; }

    /// <summary>UTC time the action occurred.</summary>
    public DateTime OccurredAtUtc { get; set; }
}
