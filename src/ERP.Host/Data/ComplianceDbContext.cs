using Microsoft.EntityFrameworkCore;

namespace ERP.Host.Data;

/// <summary>
/// The compliance pack persistence context (TDS v3.0 section 10, milestone
/// M18): the storage behind the GDPR pack: the retention policy table, the
/// legal holds, the erasure records with their plans and results, and the
/// tenant-scoped audit store. The NIS2/DORA registers (part 3) join this
/// schema. The rule engines live in the ERP.Compliance package; the
/// services delegate to them. EF InMemory tests ignore the jsonb column
/// annotations, the same way the schema registry and modeling contexts
/// keep theirs InMemory-safe.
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
    public DbSet<LegalHold> LegalHolds => Set<LegalHold>();

    /// <summary>The compliance.erasure_record rows.</summary>
    public DbSet<ErasureRecord> ErasureRecords => Set<ErasureRecord>();

    /// <summary>The compliance.audit_entry rows.</summary>
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // The GDPR pack materializes in its own schema with the TDS names:
        // compliance.retention_policy, compliance.legal_hold,
        // compliance.erasure_record and compliance.audit_entry.
        modelBuilder.Entity<RetentionPolicyRow>(entity =>
        {
            entity.ToTable("retention_policy", "compliance");
            entity.Property(p => p.RetentionClass).HasMaxLength(100).IsRequired();
            entity.Property(p => p.LegalBasis).HasMaxLength(200);
            entity.Property(p => p.Description).HasMaxLength(500);
            // One policy per class: upserts replace the row in place.
            entity.HasIndex(p => p.RetentionClass).IsUnique();
        });

        modelBuilder.Entity<LegalHold>(entity =>
        {
            entity.ToTable("legal_hold", "compliance");
            entity.Property(h => h.Module).HasMaxLength(100).IsRequired();
            entity.Property(h => h.Entity).HasMaxLength(200).IsRequired();
            entity.Property(h => h.Reason).HasMaxLength(300).IsRequired();
            entity.HasIndex(h => new { h.TenantId, h.Module, h.Entity });
        });

        modelBuilder.Entity<ErasureRecord>(entity =>
        {
            entity.ToTable("erasure_record", "compliance");
            entity.Property(r => r.Status).HasMaxLength(32).IsRequired();
            entity.Property(r => r.PlanJson).HasColumnType("jsonb").IsRequired();
            entity.Property(r => r.ResultJson).HasColumnType("jsonb");
            entity.HasIndex(r => new { r.TenantId, r.SubjectRef });
        });

        modelBuilder.Entity<AuditEntry>(entity =>
        {
            entity.ToTable("audit_entry", "compliance");
            entity.Property(a => a.Actor).HasMaxLength(200).IsRequired();
            entity.Property(a => a.Action).HasMaxLength(200).IsRequired();
            entity.Property(a => a.EntityType).HasMaxLength(200).IsRequired();
            entity.Property(a => a.EntityId).HasMaxLength(200).IsRequired();
            entity.Property(a => a.PayloadJson).HasColumnType("jsonb");
            entity.Property(a => a.RetentionClass).HasMaxLength(100);
            // The timeline scans: one index serves the tenant's audit
            // history in time order, one narrows per entity type.
            entity.HasIndex(a => new { a.TenantId, a.OccurredAtUtc });
            entity.HasIndex(a => a.EntityType);
        });
    }
}
