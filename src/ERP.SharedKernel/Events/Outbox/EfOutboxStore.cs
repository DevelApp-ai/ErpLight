using Microsoft.EntityFrameworkCore;

namespace ERP.SharedKernel.Events.Outbox;

/// <summary>
/// EF Core outbox store over <see cref="OutboxDbContext"/> (TDS v2.0 §4.6,
/// milestone M8). Due time comes from an injected <see cref="TimeProvider"/>
/// so retry scheduling is deterministic in tests.
/// <para>
/// <see cref="ClaimDueAsync"/> is designed for the single dispatcher
/// instance per host (M8). Multi-replica claim locking
/// (SELECT ... FOR UPDATE SKIP LOCKED) lands with the M13 Kubernetes
/// topology.
/// </para>
/// </summary>
public class EfOutboxStore : IOutboxStore
{
    private readonly OutboxDbContext _context;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="EfOutboxStore"/> class.
    /// </summary>
    /// <param name="context">The outbox database context.</param>
    /// <param name="timeProvider">The time source for due-time decisions.</param>
    public EfOutboxStore(OutboxDbContext context, TimeProvider timeProvider)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <inheritdoc />
    public async Task EnqueueAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        // Single SaveChanges = one INSERT inside one implicit transaction:
        // the enqueue itself is atomic.
        _context.Messages.Add(message);
        await _context.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutboxMessage>> ClaimDueAsync(int maxBatchSize, CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        return await _context.Messages
            .AsNoTracking()
            .Where(m => m.Status != OutboxMessageStatus.Dispatched
                     && m.Status != OutboxMessageStatus.Failed
                     && (m.NextAttemptAt == null || m.NextAttemptAt <= now))
            .OrderBy(m => m.OccurredAt)
            .Take(maxBatchSize)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task MarkDispatchedAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        var tracked = await _context.Messages.SingleAsync(m => m.Id == message.Id, cancellationToken);
        tracked.Status = OutboxMessageStatus.Dispatched;
        tracked.DispatchedAt = _timeProvider.GetUtcNow().UtcDateTime;
        tracked.LastError = null;
        await _context.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task MarkFailedAsync(OutboxMessage message, string error, DateTime? nextAttemptAt, CancellationToken cancellationToken = default)
    {
        var tracked = await _context.Messages.SingleAsync(m => m.Id == message.Id, cancellationToken);
        tracked.AttemptCount += 1;
        tracked.LastAttemptAt = _timeProvider.GetUtcNow().UtcDateTime;
        tracked.LastError = error.Length > 4000 ? error[..4000] : error;
        tracked.NextAttemptAt = nextAttemptAt;
        if (nextAttemptAt is null)
        {
            // Terminal failure: park the message as dead letter.
            tracked.Status = OutboxMessageStatus.Failed;
        }

        await _context.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<int> CountPendingAsync(CancellationToken cancellationToken = default)
        => await _context.Messages.CountAsync(
            m => m.Status == OutboxMessageStatus.Pending, cancellationToken);
}
