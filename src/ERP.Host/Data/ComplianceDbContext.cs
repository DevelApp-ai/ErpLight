using Microsoft.EntityFrameworkCore;

namespace ERP.Host.Data;

/// <summary>
/// The compliance persistence context (TDS v3.0 section 10, milestone
/// M18): the retention policy table, the legal holds, the erasure
/// request records, and the tenant-scoped audit store. The GDPR data
/// map is generated from schema registry annotations and never
/// persisted. EF InMemory tests ignore the jsonb column types, the same
/// way the schema registry and modeling contexts keep their jsonb
/// annotations InMemory-safe.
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
    }
}
