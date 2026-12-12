using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ERP.SharedKernel.Jobs;

/// <summary>
/// Background dispatcher for the job ledger (TDS v2.0 §4.7, milestone
/// M12). Polls the job store for pending rows, resolves the registered
/// <see cref="IJobExecutor"/> plugin matching the row's executor identity,
/// executes it with the blessed <see cref="IJobExecutionContext"/> and
/// records the outcome. Every execution is wrapped in an activity from
/// <see cref="JobTelemetry"/> (source and tags aligned with
/// DevelApp.PluginJobRunner, PJR-3) carrying the correlation id, so
/// job-path traces correlate across hosts.
/// <para>
/// Infrastructure errors (e.g. database unreachable) never crash the
/// host: the cycle logs a warning and retries after the poll interval.
/// Executor failures are recorded on the row (status Failed, error
/// message) — the schedule emits the next run.
/// </para>
/// </summary>
public class JobDispatcher : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<JobDispatcher> _logger;
    private readonly JobsOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="JobDispatcher"/> class.
    /// </summary>
    /// <param name="scopeFactory">The scope factory (per-cycle scopes).</param>
    /// <param name="logger">The logger.</param>
    /// <param name="options">The jobs options.</param>
    /// <param name="timeProvider">The time source.</param>
    public JobDispatcher(
        IServiceScopeFactory scopeFactory,
        ILogger<JobDispatcher> logger,
        IOptions<JobsOptions> options,
        TimeProvider timeProvider)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Job dispatcher: Enabled is off, staying idle");
            return;
        }

        _logger.LogInformation(
            "Job dispatcher: polling every {PollInterval}, batch {BatchSize}",
            _options.PollInterval, _options.BatchSize);

        while (!stoppingToken.IsCancellationRequested)
        {
            var executed = 0;
            try
            {
                executed = await DispatchDueOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Infrastructure errors must never crash the host: log and
                // retry after the poll interval.
                _logger.LogWarning(ex, "Job dispatch cycle failed");
            }

            if (executed == 0)
            {
                try
                {
                    await Task.Delay(_options.PollInterval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Runs one dispatch cycle: claim pending jobs, execute each via its
    /// registered executor, record the outcome. Public so hosts and tests
    /// can drive the dispatcher deterministically (mirrors the outbox
    /// dispatcher's DispatchDueOnceAsync).
    /// </summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number of jobs handled in this cycle.</returns>
    public async Task<int> DispatchDueOnceAsync(CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IJobStore>();

        var batch = await store.ClaimDueAsync(_options.BatchSize, cancellationToken);
        var executed = 0;
        foreach (var job in batch)
        {
            await ExecuteSingleAsync(scope.ServiceProvider, store, job, cancellationToken);
            executed++;
        }

        return executed;
    }

    private async Task ExecuteSingleAsync(
        IServiceProvider services,
        IJobStore store,
        Job job,
        CancellationToken cancellationToken)
    {
        var executor = services.GetServices<IJobExecutor>()
            .FirstOrDefault(executor => Matches(executor, job.JobExecutor));
        if (executor is null)
        {
            // The recorded message uses interpolation, not string.Format:
            // '{Executor}' is a display placeholder, not a format item.
            var message = $"No IJobExecutor registered for '{job.JobExecutor}'";
            await store.MarkOutcomeAsync(job, false, null, message, TimeSpan.Zero, cancellationToken);
            JobTelemetry.RecordOutcome(false, 0);
            _logger.LogWarning("Jobs: no executor registered for '{Executor}' (job {JobId})", job.JobExecutor, job.JobId);
            return;
        }

        var context = new JobExecutionContext(
            job.JobId.ToString(),
            job.CorrelationId ?? string.Empty,
            job.JobExecutor ?? string.Empty,
            job.EmittedBy,
            job.TriggerId,
            job.TriggerExpression,
            // Enqueued is stored UTC; DateTimeOffset with zero offset keeps it UTC.
            new DateTimeOffset(job.Enqueued, TimeSpan.Zero),
            cancellationToken);

        using var activity = JobTelemetry.StartJobActivity(
            context.JobId, context.CorrelationId, context.JobExecutorName, context.TriggerId, context.EmittedBy);

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var (success, returnedJobData, error) = executor.ExecuteJob(context, job.JobData ?? string.Empty);
            stopwatch.Stop();

            if (success)
            {
                var message = context.Log.Messages.Count > 0
                    ? context.Log.Messages[^1]
                    : null;
                await store.MarkOutcomeAsync(job, true, returnedJobData, message, stopwatch.Elapsed, cancellationToken);
                JobTelemetry.RecordOutcome(true, stopwatch.Elapsed.TotalMilliseconds);
                _logger.LogInformation(
                    "Jobs: {Executor} job {JobId} succeeded in {Duration}ms (correlation {CorrelationId})",
                    job.JobExecutor, job.JobId, stopwatch.Elapsed.TotalMilliseconds, context.CorrelationId);
            }
            else
            {
                await store.MarkOutcomeAsync(job, false, null, error, stopwatch.Elapsed, cancellationToken);
                JobTelemetry.RecordOutcome(false, stopwatch.Elapsed.TotalMilliseconds);
                _logger.LogWarning(
                    "Jobs: {Executor} job {JobId} failed: {Error}",
                    job.JobExecutor, job.JobId, error);
            }
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            await store.MarkOutcomeAsync(job, false, null, ex.Message, stopwatch.Elapsed, cancellationToken);
            JobTelemetry.RecordOutcome(false, stopwatch.Elapsed.TotalMilliseconds);
            _logger.LogWarning(
                ex, "Jobs: {Executor} job {JobId} crashed: {Error}",
                job.JobExecutor, job.JobId, ex.Message);
        }
    }

    private static bool Matches(IJobExecutor executor, string? jobExecutor)
    {
        if (string.IsNullOrWhiteSpace(jobExecutor))
        {
            return false;
        }

        return string.Equals(executor.Name.ToString(), jobExecutor, StringComparison.Ordinal)
            || string.Equals(executor.GetType().FullName, jobExecutor, StringComparison.Ordinal);
    }
}
