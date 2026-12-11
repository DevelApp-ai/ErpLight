using ERP.SchemaRegistry;
using Microsoft.EntityFrameworkCore;

namespace ERP.Host.Data;

/// <summary>
/// The schema registry persistence context (TDS v3.0 section 4.3, milestone
/// M15): the schema.registry catalog of registered schema documents and the
/// schema.activation table pinning each tenant's overlay versions. Schema
/// documents are stored as jsonb exactly as registered; effective schemas
/// are composed on demand and cached in memory, never persisted.
/// </summary>
public class SchemaRegistryDbContext : DbContext
{
    /// <summary>Creates the context; the host registers it with UseNpgsql.</summary>
    public SchemaRegistryDbContext(DbContextOptions<SchemaRegistryDbContext> options)
        : base(options)
    {
    }

    /// <summary>The schema.registry catalog rows (module, entity, layer, version).</summary>
    public DbSet<SchemaRegistryEntry> Registry => Set<SchemaRegistryEntry>();

    /// <summary>The schema.activation rows (tenant pins of overlay versions).</summary>
    public DbSet<SchemaActivation> Activations => Set<SchemaActivation>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // The TDS names the tables schema.registry and schema.activation; in
        // PostgreSQL they materialize as the "schema" schema with "registry"
        // and "activation" tables.
        modelBuilder.HasDefaultSchema("schema");

        modelBuilder.Entity<SchemaRegistryEntry>(entity =>
        {
            entity.ToTable("registry");
            entity.Property(e => e.Module).HasMaxLength(100).IsRequired();
            entity.Property(e => e.Entity).HasMaxLength(200).IsRequired();
            entity.Property(e => e.Layer).HasConversion<int>();
            entity.Property(e => e.Version).HasMaxLength(64).IsRequired();
            entity.Property(e => e.SchemaJson).HasColumnType("jsonb").IsRequired();
            entity.Property(e => e.Status).HasMaxLength(32).HasConversion<string>().IsRequired();
            entity.Property(e => e.Checksum).HasMaxLength(64).IsRequired();
            entity.HasIndex(e => new { e.Module, e.Entity, e.Layer, e.Version }).IsUnique();
            entity.HasIndex(e => new { e.Module, e.Entity, e.Layer, e.Status });
        });

        modelBuilder.Entity<SchemaActivation>(entity =>
        {
            entity.ToTable("activation");
            entity.Property(a => a.Module).HasMaxLength(100).IsRequired();
            entity.Property(a => a.Entity).HasMaxLength(200).IsRequired();
            entity.Property(a => a.IndustryOverlayVersion).HasMaxLength(64);
            entity.Property(a => a.CompanyOverlayVersion).HasMaxLength(64);
            entity.HasIndex(a => new { a.TenantId, a.Module, a.Entity }).IsUnique();
        });
    }
}
