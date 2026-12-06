using Microsoft.EntityFrameworkCore;

namespace ERP.SharedKernel.Jobs;

/// <summary>
/// DbContext for the job ledger (TDS v2.0 §4.7, milestone M12): one
/// PostgreSQL schema ("jobs", table "jobs") in the application database,
/// registered by the host with the same connection string as
/// <see cref="Events.Outbox.OutboxDbContext"/> and migrated at startup the
/// same way. Schema-per-area keeps the job ledger separate from plugin
/// schemas.
/// </summary>
public class JobDbContext : DbContext
{
    /// <summary>
    /// The PostgreSQL schema owned by the job ledger.
    /// </summary>
    public const string SchemaName = "jobs";

    /// <summary>
    /// Initializes a new instance of the <see cref="JobDbContext"/> class.
    /// </summary>
    /// <param name="options">The context options.</param>
    public JobDbContext(DbContextOptions<JobDbContext> options)
        : base(options)
    {
    }

    /// <summary>
    /// Gets the job ledger rows.
    /// </summary>
    public DbSet<Job> Jobs => Set<Job>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema(SchemaName);

        var job = modelBuilder.Entity<Job>();
        job.ToTable("jobs");
        job.HasKey(j => j.JobId);
        job.Property(j => j.JobExecutor).HasMaxLength(450);
        job.Property(j => j.CorrelationId).HasMaxLength(128);
        job.Property(j => j.EmittedBy).HasMaxLength(256);
        job.Property(j => j.TriggerId).HasMaxLength(450);
        job.Property(j => j.TriggerExpression).HasMaxLength(256);
        job.Property(j => j.JobExecutionMessage).HasMaxLength(4000);

        // Claim-scan index for the dispatcher's pending query.
        job.HasIndex(j => j.JobStatus);
    }
}
