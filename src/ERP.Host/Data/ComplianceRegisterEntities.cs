namespace ERP.Host.Data;

/// <summary>
/// One compliance.incident row (TDS v3.0 sections 10.2 and 10.3,
/// milestone M18): one incident carrying BOTH regulation field sets on
/// the same entity, per the section 10.3 design note (one incident
/// register, not two incident systems). The NIS2 fields carry the
/// Article 21 reporting clock (24h early warning, 72h notification,
/// 1-month final report) and the reporting state; the DORA fields
/// carry the ICT incident classification and its own timeline, null
/// when the incident is not DORA-relevant.
/// </summary>
public class IncidentRow
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the incident belongs to, or null for host level.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>The affected plugin module.</summary>
    public string Module { get; set; } = string.Empty;

    /// <summary>The incident title, e.g. "Order API outage".</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>The severity code, e.g. "major" or "minor" (NIS2 significant-impact taxonomy).</summary>
    public string Severity { get; set; } = string.Empty;

    /// <summary>The day the incident was detected.</summary>
    public DateOnly DetectedOn { get; set; }

    /// <summary>What happened; the reporting templates pre-fill from this.</summary>
    public string? Description { get; set; }

    /// <summary>The day the NIS2 early warning is due (detection + 24h, day granularity).</summary>
    public DateOnly EarlyWarningDueOn { get; set; }

    /// <summary>The day the NIS2 notification is due (detection + 72h, day granularity).</summary>
    public DateOnly NotificationDueOn { get; set; }

    /// <summary>The day the NIS2 final report is due (detection + 1 month).</summary>
    public DateOnly FinalReportDueOn { get; set; }

    /// <summary>The NIS2 reporting state: detected, early-warning-sent, notified, final-report-sent.</summary>
    public string Nis2Status { get; set; } = "detected";

    /// <summary>The DORA ICT incident classification, e.g. "major-ict-incident"; null when not DORA-relevant.</summary>
    public string? DoraClassification { get; set; }

    /// <summary>The DORA reporting state: classified, notified; null when not DORA-relevant.</summary>
    public string? DoraStatus { get; set; }

    /// <summary>The day the DORA initial notification is due; null when not DORA-relevant.</summary>
    public DateOnly? DoraReportDueOn { get; set; }

    /// <summary>Who registered the incident.</summary>
    public string RegisteredBy { get; set; } = string.Empty;

    /// <summary>UTC creation time.</summary>
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// One compliance.risk_entry row (TDS v3.0 section 10.2, milestone
/// M18): the module-level risk register entry backing the NIS2 Article
/// 21(2)(a) risk-analysis measure, with its control status.
/// </summary>
public class RiskEntryRow
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the risk belongs to, or null.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>The module the risk is registered for.</summary>
    public string Module { get; set; } = string.Empty;

    /// <summary>The risk code, unique per module and tenant, e.g. "R1".</summary>
    public string RiskCode { get; set; } = string.Empty;

    /// <summary>What the risk is.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>The control status: planned, implemented or verified.</summary>
    public string ControlStatus { get; set; } = "planned";

    /// <summary>UTC creation time.</summary>
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// One compliance.control_assessment row (TDS v3.0 section 10.2,
/// milestone M18): one control self-assessment answer backing the NIS2
/// Article 21(2)(f) effectiveness-assessment measure, with the evidence
/// payload the export carries.
/// </summary>
public class ControlAssessmentRow
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the assessment belongs to, or null.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>The module whose control was assessed.</summary>
    public string Module { get; set; } = string.Empty;

    /// <summary>The assessed control, e.g. "mfa-enforced" for the Article 21(2)(j) measure.</summary>
    public string ControlName { get; set; } = string.Empty;

    /// <summary>The assessment status: effective, partial or missing.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>The evidence payload (checklist answers, links), stored as jsonb.</summary>
    public string? EvidenceJson { get; set; }

    /// <summary>The day the control was assessed.</summary>
    public DateOnly AssessedOn { get; set; }

    /// <summary>Who assessed the control.</summary>
    public string AssessedBy { get; set; } = string.Empty;

    /// <summary>UTC creation time.</summary>
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// One compliance.ict_service row (TDS v3.0 section 10.3, milestone
/// M18): the register of ICT services from third-party providers, the
/// DORA register of information. Entries link to the M16 legal
/// contract register through ContractRef and carry the contract clause
/// tracking payload.
/// </summary>
public class IctServiceRow
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the service belongs to, or null.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>The third-party provider, e.g. the hosting or carrier supplier.</summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>What the provider delivers.</summary>
    public string ServiceDescription { get; set; } = string.Empty;

    /// <summary>The criticality code: critical, important or supporting.</summary>
    public string Criticality { get; set; } = string.Empty;

    /// <summary>The linked M16 legal.contract row; null when there is no registered contract yet.</summary>
    public Guid? ContractRef { get; set; }

    /// <summary>The contract clause tracking payload (security clauses), stored as jsonb.</summary>
    public string? ContractClausesJson { get; set; }

    /// <summary>UTC creation time.</summary>
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// One compliance.ai_register row (TDS v3.0 section 10.4, milestone
/// M18): one registered AI capability with its tier, transparency
/// artifact and evaluation record, so a deployer answers "which AI
/// systems do you run?" in one export. The assistant suite is designed
/// as transparency-obligation territory, not high-risk; prohibited
/// capabilities are refused at registration.
/// </summary>
public class AiRegisterRow
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant running the capability, or null for host level.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>The registered capability, e.g. "contract-qa-assistant"; unique per tenant.</summary>
    public string Capability { get; set; } = string.Empty;

    /// <summary>The AI Act tier: transparency or high-risk; prohibited is refused.</summary>
    public string Tier { get; set; } = string.Empty;

    /// <summary>A reference to the transparency artifact (labeling, disclosure text).</summary>
    public string? TransparencyArtifactRef { get; set; }

    /// <summary>The evaluation record payload (dataset, scores, approvals), stored as jsonb.</summary>
    public string? EvaluationRecordJson { get; set; }

    /// <summary>UTC creation time.</summary>
    public DateTime CreatedAtUtc { get; set; }
}
