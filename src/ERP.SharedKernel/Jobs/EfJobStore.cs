using Microsoft.EntityFrameworkCore;

namespace ERP.SharedKernel.Jobs;

/// <summary>
/// EF Core job store over <see cref="JobDbContext"/> (TDS v2.0 §4.7,
/// milestone M12), mirroring the M8 outbox store: due ordering is
/// deterministic via an injected <see cref="TimeProvider"/>.
/// <para>
/// <see cref="ClaimDueAsync"/> is designed for the single dispatcher
/// instance per host; multi-replica claim locking lands with the M13
/// Kubernetes topology together with the outbox's.
/// </para>
/// <para>
/// Rows are claimed pending and marked with their outcome in one update: a
/// host crash mid-execution leaves the row pending and the job re-executes
/// on the next pass (at-least-once; executors must be idempotent — the
/// same contract the PJR JobRunner has when it dies between database
/// updates).
/// </para>
/// </summary>
public class EfJobStore : IJobStore
{
    private readonly JobDbContext _context;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="EfJobStore"/> class.
    /// </summary>
    /// <param name="context">The job ledger database context.</param>
    /// <param name="timeProvider">The time source for outcome timestamps.</param>
    public EfJobStore(JobDbContext context, TimeProvider timeProvider)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <inheritdoc />
    public async Task EnqueueAsync(Job job, CancellationToken cancellationToken = default)
    {
        // Single SaveChanges = one INSERT inside one implicit transaction.
        _context.Jobs.Add(job);
        await _context.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Job>> ClaimDueAsync(int maxBatchSize, CancellationToken cancellationToken = default)
    {
        return await _context.Jobs
            .AsNoTracking()
            .Where(j => j.JobStatus == JobStatus.Pending)
            .OrderBy(j => j.Enqueued)
            .ThenBy(j => j.JobId)
            .Take(maxBatchSize)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task MarkOutcomeAsync(Job job, bool success, string? returnedJobData, string? message, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        var tracked = await _context.Jobs.SingleAsync(j => j.JobId == job.JobId, cancellationToken);
        tracked.JobStatus = success ? JobStatus.Success : JobStatus.Failed;
        tracked.JobExecutionDuration = duration;
        tracked.JobExecutionMessage = Truncate(message, 4000);
        tracked.LastOutcomeAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
        if (success && !string.IsNullOrEmpty(returnedJobData))
        {
            tracked.JobData = returnedJobData;
        }

        await _context.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<int> CountPendingAsync(CancellationToken cancellationToken = default)
        => await _context.Jobs.CountAsync(j => j.JobStatus == JobStatus.Pending, cancellationToken);

    private static string? Truncate(string? value, int maxLength)
        => value is null ? null : (value.Length > maxLength ? value[..maxLength] : value);
}
