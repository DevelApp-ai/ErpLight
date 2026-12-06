namespace ERP.SharedKernel.Jobs;

/// <summary>
/// Persistence contract for the job ledger (TDS v2.0 §4.7, milestone M12).
/// The default EF Core implementation writes to <see cref="JobDbContext"/>;
/// tests use fakes.
/// </summary>
public interface IJobStore
{
    /// <summary>
    /// Persists a new pending job row. The insert is atomic: once this
    /// returns, the emitted job cannot be lost.
    /// </summary>
    /// <param name="job">The job to enqueue.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task representing the enqueue operation.</returns>
    Task EnqueueAsync(Job job, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns up to <paramref name="maxBatchSize"/> pending jobs, oldest
    /// first, for the dispatcher to execute.
    /// </summary>
    /// <param name="maxBatchSize">The maximum number of jobs to claim.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The claimed jobs.</returns>
    Task<IReadOnlyList<Job>> ClaimDueAsync(int maxBatchSize, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records the outcome of an execution: status, duration, message and
    /// (on success) the returned job data. On success a non-empty
    /// <paramref name="returnedJobData"/> replaces the row's JobData,
    /// mirroring PJR's "job data may be updated by execution" semantics.
    /// </summary>
    /// <param name="job">The executed job.</param>
    /// <param name="success">Whether the execution succeeded.</param>
    /// <param name="returnedJobData">The data returned by the executor.</param>
    /// <param name="message">The execution message (error, or last log entry).</param>
    /// <param name="duration">The execution duration.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task representing the update operation.</returns>
    Task MarkOutcomeAsync(Job job, bool success, string? returnedJobData, string? message, TimeSpan duration, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the jobs currently waiting for execution.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number of pending jobs.</returns>
    Task<int> CountPendingAsync(CancellationToken cancellationToken = default);
}
