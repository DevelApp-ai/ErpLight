using Microsoft.EntityFrameworkCore;

namespace ERP.Host.Data;

/// <summary>
/// The compliance persistence context (TDS v3.0 section 10, milestone
/// M18): the retention policy table, the legal holds, the erasure
/// request records, the tenant-scoped audit store, and the part 3
/// registers: the NIS2/DORA incident register, the module risk register
/// with control self-assessments, the ICT third-party services
/// register and the AI register, plus the M20 resilience-testing records
/// of the DORA deep pack. The GDPR data map is generated from
/// schema registry annotations and never persisted. EF InMemory tests
/// ignore the jsonb column types, the same way the schema registry and
/// modeling contexts keep their jsonb annotations InMemory-safe.
/// </summary>
public class ComplianceDbContext : DbContext
{
    /// <summary>Creates the context; the host registers it with UseNpgsql.</summary>
    public ComplianceDbContext(DbContextOptions<ComplianceDbContext> options)
        : base(options)
    {
    }

    /// <summary>The compliance.retention_policy rows.</summary>
    public DbSet<RetentionPolicyRow> RetentionPolicies => Set<RetentionPolicyRow>();

    /// <summary>The compliance.legal_hold rows.</summary>
    public DbSet<LegalHoldRow> LegalHolds => Set<LegalHoldRow>();

    /// <summary>The compliance.erasure_request rows.</summary>
    public DbSet<ErasureRequestRow> ErasureRequests => Set<ErasureRequestRow>();

    /// <summary>The compliance.audit_entry rows.</summary>
    public DbSet<AuditEntryRow> AuditEntries => Set<AuditEntryRow>();

    /// <summary>The compliance.incident rows (NIS2 and DORA field sets, TDS section 10.3 design note).</summary>
    public DbSet<IncidentRow> Incidents => Set<IncidentRow>();

    /// <summary>The compliance.risk_entry rows.</summary>
    public DbSet<RiskEntryRow> RiskEntries => Set<RiskEntryRow>();

    /// <summary>The compliance.control_assessment rows.</summary>
    public DbSet<ControlAssessmentRow> ControlAssessments => Set<ControlAssessmentRow>();

    /// <summary>The compliance.ict_service rows.</summary>
    public DbSet<IctServiceRow> IctServices => Set<IctServiceRow>();

    /// <summary>The compliance.ai_register rows.</summary>
    public DbSet<AiRegisterRow> AiEntries => Set<AiRegisterRow>();

    /// <summary>The compliance.resilience_test rows (DORA deep pack, M20).</summary>
    public DbSet<ResilienceTestRow> ResilienceTests => Set<ResilienceTestRow>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Every family materializes in the compliance schema with the TDS
        // table names: compliance.retention_policy, compliance.legal_hold,
        // compliance.erasure_request and compliance.audit_entry.
        modelBuilder.HasDefaultSchema("compliance");

        modelBuilder.Entity<RetentionPolicyRow>(entity =>
        {
            entity.ToTable("retention_policy");
            entity.HasKey(policy => policy.RetentionClass);
            entity.Property(policy => policy.RetentionClass).HasMaxLength(100).IsRequired();
            entity.Property(policy => policy.LegalBasis).HasMaxLength(200);
            entity.Property(policy => policy.Description).HasMaxLength(500);
        });

        modelBuilder.Entity<LegalHoldRow>(entity =>
        {
            entity.ToTable("legal_hold");
            entity.Property(hold => hold.Module).HasMaxLength(100).IsRequired();
            entity.Property(hold => hold.Entity).HasMaxLength(200).IsRequired();
            entity.Property(hold => hold.Reason).HasMaxLength(500).IsRequired();
            // One hold per (module, entity, tenant): a second hold for the
            // same scope adds no information, the reason is already
            // recorded.
            entity.HasIndex(hold => new { hold.Module, hold.Entity, hold.TenantId }).IsUnique();
        });

        modelBuilder.Entity<ErasureRequestRow>(entity =>
        {
            entity.ToTable("erasure_request");
            entity.Property(request => request.RequestedBy).HasMaxLength(200).IsRequired();
            entity.Property(request => request.Reason).HasMaxLength(500);
            entity.Property(request => request.Status).HasMaxLength(32).IsRequired();
            entity.Property(request => request.PlanJson).HasColumnType("jsonb").IsRequired();
            entity.HasIndex(request => request.PartyRef);
            entity.HasIndex(request => new { request.TenantId, request.RequestedAtUtc });
        });

        modelBuilder.Entity<AuditEntryRow>(entity =>
        {
            entity.ToTable("audit_entry");
            entity.Property(entry => entry.Actor).HasMaxLength(200).IsRequired();
            entity.Property(entry => entry.Action).HasMaxLength(100).IsRequired();
            entity.Property(entry => entry.Module).HasMaxLength(100).IsRequired();
            entity.Property(entry => entry.Entity).HasMaxLength(200).IsRequired();
            entity.Property(entry => entry.PayloadJson).HasColumnType("jsonb");
            entity.Property(entry => entry.RetentionClass).HasMaxLength(100);
            entity.HasIndex(entry => new { entry.TenantId, entry.OccurredAtUtc });
            entity.HasIndex(entry => new { entry.Module, entry.Entity });
        });

        modelBuilder.Entity<IncidentRow>(entity =>
        {
            entity.ToTable("incident");
            entity.Property(incident => incident.Module).HasMaxLength(100).IsRequired();
            entity.Property(incident => incident.Title).HasMaxLength(300).IsRequired();
            entity.Property(incident => incident.Severity).HasMaxLength(50).IsRequired();
            entity.Property(incident => incident.Description).HasMaxLength(2000);
            entity.Property(incident => incident.Nis2Status).HasMaxLength(32).IsRequired();
            entity.Property(incident => incident.DoraClassification).HasMaxLength(100);
            entity.Property(incident => incident.DoraStatus).HasMaxLength(32);
            entity.Property(incident => incident.RegisteredBy).HasMaxLength(200).IsRequired();
            entity.HasIndex(incident => new { incident.TenantId, incident.DetectedOn });
        });

        modelBuilder.Entity<RiskEntryRow>(entity =>
        {
            entity.ToTable("risk_entry");
            entity.Property(entry => entry.Module).HasMaxLength(100).IsRequired();
            entity.Property(entry => entry.RiskCode).HasMaxLength(50).IsRequired();
            entity.Property(entry => entry.Description).HasMaxLength(2000).IsRequired();
            entity.Property(entry => entry.ControlStatus).HasMaxLength(32).IsRequired();
            entity.HasIndex(entry => new { entry.TenantId, entry.Module, entry.RiskCode }).IsUnique();
        });

        modelBuilder.Entity<ControlAssessmentRow>(entity =>
        {
            entity.ToTable("control_assessment");
            entity.Property(assessment => assessment.Module).HasMaxLength(100).IsRequired();
            entity.Property(assessment => assessment.ControlName).HasMaxLength(200).IsRequired();
            entity.Property(assessment => assessment.Status).HasMaxLength(32).IsRequired();
            entity.Property(assessment => assessment.EvidenceJson).HasColumnType("jsonb");
            entity.Property(assessment => assessment.AssessedBy).HasMaxLength(200).IsRequired();
            entity.HasIndex(assessment => new { assessment.TenantId, assessment.Module, assessment.AssessedOn });
        });

        modelBuilder.Entity<IctServiceRow>(entity =>
        {
            entity.ToTable("ict_service");
            entity.Property(service => service.Provider).HasMaxLength(200).IsRequired();
            entity.Property(service => service.ServiceDescription).HasMaxLength(2000).IsRequired();
            entity.Property(service => service.Criticality).HasMaxLength(32).IsRequired();
            entity.Property(service => service.ContractClausesJson).HasColumnType("jsonb");
            entity.HasIndex(service => new { service.TenantId, service.Provider });
            entity.HasIndex(service => service.ContractRef);
        });

        modelBuilder.Entity<AiRegisterRow>(entity =>
        {
            entity.ToTable("ai_register");
            entity.Property(entry => entry.Capability).HasMaxLength(200).IsRequired();
            entity.Property(entry => entry.Tier).HasMaxLength(32).IsRequired();
            entity.Property(entry => entry.TransparencyArtifactRef).HasMaxLength(400);
            entity.Property(entry => entry.EvaluationRecordJson).HasColumnType("jsonb");
            entity.HasIndex(entry => new { entry.TenantId, entry.Capability }).IsUnique();
        });

        modelBuilder.Entity<ResilienceTestRow>(entity =>
        {
            entity.ToTable("resilience_test");
            entity.Property(test => test.Module).HasMaxLength(100).IsRequired();
            entity.Property(test => test.ScenarioName).HasMaxLength(200).IsRequired();
            entity.Property(test => test.Outcome).HasMaxLength(32).IsRequired();
            entity.Property(test => test.FindingsJson).HasColumnType("jsonb");
            entity.Property(test => test.TestedBy).HasMaxLength(200).IsRequired();
            entity.HasIndex(test => new { test.TenantId, test.Module, test.TestedOn });
        });
    }
}
