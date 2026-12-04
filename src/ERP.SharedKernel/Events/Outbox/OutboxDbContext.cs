using Microsoft.EntityFrameworkCore;

namespace ERP.SharedKernel.Events.Outbox;

/// <summary>
/// DbContext for the outbox (TDS v2.0 §4.6, milestone M8): one PostgreSQL
/// schema ("outbox", table "integration_events") shared by all plugins.
/// The host registers this context with the same connection string as the
/// application database and migrates it at startup like any plugin data
/// module. Schema-per-area keeps the outbox separate from plugin schemas.
/// </summary>
public class OutboxDbContext : DbContext
{
    /// <summary>
    /// The PostgreSQL schema owned by the outbox.
    /// </summary>
    public const string SchemaName = "outbox";

    /// <summary>
    /// Initializes a new instance of the <see cref="OutboxDbContext"/> class.
    /// </summary>
    /// <param name="options">The context options.</param>
    public OutboxDbContext(DbContextOptions<OutboxDbContext> options)
        : base(options)
    {
    }

    /// <summary>
    /// Gets the persisted integration events.
    /// </summary>
    public DbSet<OutboxMessage> Messages => Set<OutboxMessage>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema(SchemaName);

        var message = modelBuilder.Entity<OutboxMessage>();
        message.ToTable("integration_events");
        message.HasKey(m => m.Id);
        message.Property(m => m.EventType).IsRequired().HasMaxLength(200);
        message.Property(m => m.Payload).IsRequired();
        message.Property(m => m.SourceModule).IsRequired().HasMaxLength(100);
        message.Property(m => m.CorrelationId).HasMaxLength(100);
        message.Property(m => m.LastError).HasMaxLength(4000);
        message.Property(m => m.OccurredAt).IsRequired();
        message.Property(m => m.CreatedAt).IsRequired();

        // Due-scan index for the dispatcher's claim query (status + due time).
        message.HasIndex(m => new { m.Status, m.NextAttemptAt });
        message.HasIndex(m => m.EventType);
    }
}
