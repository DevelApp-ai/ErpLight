using ERP.SharedKernel.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Quartz;

namespace ERP.Host.Services.Jobs;

/// <summary>
/// Quartz bridge job (TDS v2.0 §4.7, milestone M12): each fire emits one
/// pending row into the job ledger; the SharedKernel
/// <see cref="JobDispatcher"/> then executes the row via the registered
/// <see cref="IJobExecutor"/> plugin. This is the "Quartz.NET
/// cron/interval" schedule source; the row carries the schedule metadata
/// (trigger id, expression, next fire time) per the TDS §4.7 contract.
/// </summary>
[DisallowConcurrentExecution]
public class QuartzEmissionJob : IJob
{
    /// <summary>JobDataMap key: the executor identity.</summary>
    public const string ExecutorKey = "erplight.jobs.executor";

    /// <summary>JobDataMap key: the schedule name.</summary>
    public const string ScheduleNameKey = "erplight.jobs.scheduleName";

    /// <summary>JobDataMap key: the job's JSON payload.</summary>
    public const string JobDataKey = "erplight.jobs.jobData";

    /// <summary>JobDataMap key: the schedule expression (cron or interval).</summary>
    public const string TriggerExpressionKey = "erplight.jobs.triggerExpression";

    /// <summary>
    /// The emitter identity recorded on job rows (EmittedBy, decision #89).
    /// </summary>
    public const string EmittedBy = "ERP.Host";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<QuartzEmissionJob> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="QuartzEmissionJob"/>
    /// class.
    /// </summary>
    /// <param name="scopeFactory">The scope factory (scoped job store).</param>
    /// <param name="logger">The logger.</param>
    public QuartzEmissionJob(IServiceScopeFactory scopeFactory, ILogger<QuartzEmissionJob> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task Execute(Quartz.IJobExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var map = context.MergedJobDataMap;
        var executor = map.GetString(ExecutorKey);
        var scheduleName = map.GetString(ScheduleNameKey);
        var jobData = map.GetString(JobDataKey);
        var triggerExpression = map.GetString(TriggerExpressionKey);
        var nextFireAtUtc = context.Trigger?.GetNextFireTimeUtc()?.UtcDateTime;

        var job = BuildJob(executor, jobData, context.Trigger?.Key?.Name, triggerExpression, nextFireAtUtc);

        using var scope = _scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IJobStore>();
        await store.EnqueueAsync(job, context.CancellationToken);

        _logger.LogInformation(
            "Jobs: schedule {Schedule} emitted job {JobId} for executor {Executor} (correlation {CorrelationId})",
            scheduleName, job.JobId, job.JobExecutor, job.CorrelationId);
    }

    /// <summary>
    /// Builds the emitted job row (public so tests can verify the emission
    /// contract deterministically without a live Quartz scheduler).
    /// </summary>
    /// <param name="executor">The executor identity.</param>
    /// <param name="jobData">The job's JSON payload.</param>
    /// <param name="triggerId">The Quartz trigger key, if any.</param>
    /// <param name="triggerExpression">The schedule expression, if any.</param>
    /// <param name="nextFireAtUtc">The trigger's next fire time (UTC), if any.</param>
    /// <returns>The pending job row.</returns>
    public static Job BuildJob(
        string? executor,
        string? jobData,
        string? triggerId,
        string? triggerExpression,
        DateTime? nextFireAtUtc)
    {
        return new Job
        {
            JobExecutor = executor,
            JobData = jobData,
            CorrelationId = Guid.NewGuid().ToString("N"),
            EmittedBy = EmittedBy,
            TriggerId = triggerId,
            TriggerExpression = triggerExpression,
            NextFireAtUtc = nextFireAtUtc,
            JobStatus = JobStatus.Pending
        };
    }
}
