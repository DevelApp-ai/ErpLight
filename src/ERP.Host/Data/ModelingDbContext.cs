using Microsoft.EntityFrameworkCore;

namespace ERP.Host.Data;

/// <summary>
/// The modeling primitives persistence context (TDS v3.0 section 6,
/// milestone M16): the storage behind the primitive families: the
/// taxonomy.category tree (ltree paths), the party.relationship_type,
/// party.relationship and party.contact_mechanism tables, the
/// ownership.owner and ownership.derivation registries, the registered
/// status.transition tables, and the legal.contract and legal.obligation
/// registers. The rules.decision_table registry (milestone M17) stores
/// the versioned tier T2 decision tables. Rule engines live in the
/// ERP.ModelingPrimitives package; the services delegate to them. EF InMemory tests ignore the
/// PostgreSQL-specific column types and index methods (ltree, jsonb,
/// GiST), the same way the schema registry context keeps its jsonb
/// annotations InMemory-safe.
/// </summary>
public class ModelingDbContext : DbContext
{
    /// <summary>Creates the context; the host registers it with UseNpgsql.</summary>
    public ModelingDbContext(DbContextOptions<ModelingDbContext> options)
        : base(options)
    {
    }

    /// <summary>The taxonomy.category rows.</summary>
    public DbSet<TaxonomyCategory> Categories => Set<TaxonomyCategory>();

    /// <summary>The party.relationship_type registry rows.</summary>
    public DbSet<PartyRelationshipType> RelationshipTypes => Set<PartyRelationshipType>();

    /// <summary>The party.relationship rows.</summary>
    public DbSet<PartyRelationship> Relationships => Set<PartyRelationship>();

    /// <summary>The party.contact_mechanism rows.</summary>
    public DbSet<PartyContactMechanism> ContactMechanisms => Set<PartyContactMechanism>();

    /// <summary>The ownership.owner registry rows.</summary>
    public DbSet<OwnershipOwnerEntry> Owners => Set<OwnershipOwnerEntry>();

    /// <summary>The ownership.derivation registry rows.</summary>
    public DbSet<OwnershipDerivationEntry> Derivations => Set<OwnershipDerivationEntry>();

    /// <summary>The registered status.transition rows.</summary>
    public DbSet<StatusTransitionRow> StatusTransitions => Set<StatusTransitionRow>();

    /// <summary>The legal.contract rows.</summary>
    public DbSet<LegalContract> Contracts => Set<LegalContract>();

    /// <summary>The legal.obligation rows.</summary>
    public DbSet<LegalObligation> Obligations => Set<LegalObligation>();

    /// <summary>The rules.decision_table rows.</summary>
    public DbSet<DecisionTableRow> DecisionTables => Set<DecisionTableRow>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Each family materializes in its own schema with the TDS table
        // names: taxonomy.category, party.*, ownership.*, status.* and
        // legal.*.
        modelBuilder.Entity<TaxonomyCategory>(entity =>
        {
            entity.ToTable("category", "taxonomy");
            entity.Property(c => c.Name).HasMaxLength(200).IsRequired();
            entity.Property(c => c.Path).HasColumnType("ltree").IsRequired();
            entity.HasIndex(c => new { c.TenantId, c.ParentId, c.Name }).IsUnique();
            // The ltree path index is a GiST index so the tree queries use
            // ltree operators at DB scale (verified on the Z-13 rig).
            entity.HasIndex(c => c.Path).HasMethod("gist");
        });

        modelBuilder.Entity<PartyRelationshipType>(entity =>
        {
            entity.ToTable("relationship_type", "party");
            entity.HasKey(t => t.Code);
            entity.Property(t => t.Code).HasMaxLength(100).IsRequired();
            entity.Property(t => t.InverseCode).HasMaxLength(100);
        });

        modelBuilder.Entity<PartyRelationship>(entity =>
        {
            entity.ToTable("relationship", "party");
            entity.Property(r => r.TypeCode).HasMaxLength(100).IsRequired();
            entity.Property(r => r.AttributesJson).HasColumnType("jsonb");
            entity.HasIndex(r => new { r.FromPartyRef, r.TypeCode });
            entity.HasIndex(r => new { r.ToPartyRef, r.TypeCode });
            // The service refuses overlapping duplicates per type
            // in-process (the primitives Overlaps rule, inclusive bounds);
            // the PostgreSQL exclusion constraint that mirrors the rule is
            // a DB-scale item verified on the Z-13 rig.
        });

        modelBuilder.Entity<PartyContactMechanism>(entity =>
        {
            entity.ToTable("contact_mechanism", "party");
            entity.Property(c => c.Type).HasMaxLength(50).IsRequired();
            entity.Property(c => c.Value).HasMaxLength(500).IsRequired();
            entity.Property(c => c.ConsentBasis).HasMaxLength(200);
            entity.Property(c => c.ConsentSource).HasMaxLength(200);
            entity.HasIndex(c => new { c.PartyRef, c.Type });
        });

        modelBuilder.Entity<OwnershipOwnerEntry>(entity =>
        {
            entity.ToTable("owner", "ownership");
            entity.HasKey(o => o.Id);
            entity.Property(o => o.Id).HasMaxLength(200).IsRequired();
            entity.Property(o => o.Role).HasMaxLength(200).IsRequired();
            entity.Property(o => o.Team).HasMaxLength(200);
        });

        modelBuilder.Entity<OwnershipDerivationEntry>(entity =>
        {
            entity.ToTable("derivation", "ownership");
            entity.Property(d => d.SourcePath).HasMaxLength(400).IsRequired();
            entity.Property(d => d.TargetPathsJson).HasColumnType("jsonb").IsRequired();
            entity.Property(d => d.Transform).HasMaxLength(200);
            entity.Property(d => d.Version).HasMaxLength(64);
            entity.HasIndex(d => d.SourcePath);
        });

        modelBuilder.Entity<StatusTransitionRow>(entity =>
        {
            entity.ToTable("transition", "status");
            entity.Property(t => t.Module).HasMaxLength(100).IsRequired();
            entity.Property(t => t.Entity).HasMaxLength(200).IsRequired();
            entity.Property(t => t.FromStatus).HasMaxLength(100).IsRequired();
            entity.Property(t => t.ToStatus).HasMaxLength(100).IsRequired();
            entity.Property(t => t.Guard).HasMaxLength(200);
            entity.Property(t => t.SideEffectsJson).HasColumnType("jsonb");
            entity.HasIndex(t => new { t.Module, t.Entity, t.FromStatus, t.ToStatus }).IsUnique();
        });

        modelBuilder.Entity<LegalContract>(entity =>
        {
            entity.ToTable("contract", "legal");
            entity.Property(c => c.TermSchemaRef).HasMaxLength(400);
            entity.HasIndex(c => c.RelationshipRef);
        });

        modelBuilder.Entity<LegalObligation>(entity =>
        {
            entity.ToTable("obligation", "legal");
            entity.Property(o => o.ObligationType).HasMaxLength(100).IsRequired();
            entity.Property(o => o.DueRule).HasMaxLength(200);
            entity.Property(o => o.Status).HasMaxLength(32).IsRequired();
            entity.HasIndex(o => new { o.ContractRef, o.Status });
            entity.HasIndex(o => new { o.Status, o.DueOn });
        });

        modelBuilder.Entity<DecisionTableRow>(entity =>
        {
            entity.ToTable("decision_table", "rules");
            entity.Property(t => t.Code).HasMaxLength(200).IsRequired();
            entity.Property(t => t.DefinitionJson).HasColumnType("jsonb").IsRequired();
            // One row per (code, version, tenant) slot: re-registering the
            // same slot replaces the definition in place. The tenant-aware
            // effective-table read scans per (code, tenant).
            entity.HasIndex(t => new { t.Code, t.Version, t.TenantId }).IsUnique();
            entity.HasIndex(t => new { t.Code, t.TenantId });
        });
    }
}
