using ERP.SharedKernel.Jobs;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quartz;

namespace ERP.Host.Services.Jobs;

/// <summary>
/// Registers the configured <see cref="JobsOptions.Schedules"/> as Quartz
/// jobs/triggers (TDS v2.0 §4.7, milestone M12): cron schedules via
/// <c>WithCronSchedule</c>, simple repeating intervals via
/// <c>WithSimpleSchedule</c>. Each fire runs <see cref="QuartzEmissionJob"/>,
/// which emits a job row for the <see cref="JobDispatcher"/> to execute.
/// The scheduler lifecycle itself is owned by the
/// <c>AddQuartzHostedService</c> registration; this service only schedules.
/// A schedule that cannot be registered (missing executor, invalid cron,
/// neither cron nor interval) is logged and skipped — a bad schedule entry
/// must not keep the host from starting.
/// </summary>
public class QuartzJobScheduler : IHostedService
{
    private readonly ISchedulerFactory _schedulerFactory;
    private readonly JobsOptions _options;
    private readonly ILogger<QuartzJobScheduler> _logger;
    private IScheduler? _scheduler;

    /// <summary>
    /// Initializes a new instance of the <see cref="QuartzJobScheduler"/>
    /// class.
    /// </summary>
    /// <param name="schedulerFactory">The Quartz scheduler factory.</param>
    /// <param name="options">The jobs options.</param>
    /// <param name="logger">The logger.</param>
    public QuartzJobScheduler(
        ISchedulerFactory schedulerFactory,
        IOptions<JobsOptions> options,
        ILogger<QuartzJobScheduler> logger)
    {
        _schedulerFactory = schedulerFactory ?? throw new ArgumentNullException(nameof(schedulerFactory));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Jobs: dispatcher disabled, no Quartz schedules registered");
            return;
        }

        _scheduler = await _schedulerFactory.GetScheduler(cancellationToken);
        var registered = 0;
        foreach (var schedule in _options.Schedules)
        {
            if (string.IsNullOrWhiteSpace(schedule.JobExecutor))
            {
                _logger.LogWarning(
                    "Jobs: schedule {Name} has no JobExecutor, skipping",
                    string.IsNullOrEmpty(schedule.Name) ? "<unnamed>" : schedule.Name);
                continue;
            }

            try
            {
                var detail = BuildJobDetail(schedule);
                var trigger = BuildTrigger(schedule);
                await _scheduler.ScheduleJob(detail, trigger, cancellationToken);
                registered++;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex, "Jobs: schedule {Name} could not be registered (cron '{Cron}', interval {Interval}s), skipping",
                    string.IsNullOrEmpty(schedule.Name) ? "<unnamed>" : schedule.Name,
                    schedule.CronExpression, schedule.IntervalSeconds);
            }
        }

        _logger.LogInformation("Jobs: {Count} Quartz schedule(s) registered", registered);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        // Scheduler shutdown is owned by the Quartz hosted service.
        return Task.CompletedTask;
    }

    /// <summary>
    /// Builds the Quartz job detail for one schedule (public so tests can
    /// verify the job/trigger contract without a live scheduler).
    /// </summary>
    /// <param name="schedule">The schedule configuration.</param>
    /// <returns>The job detail.</returns>
    public static IJobDetail BuildJobDetail(JobScheduleOptions schedule)
    {
        var builder = JobBuilder.Create<QuartzEmissionJob>()
            .WithIdentity(schedule.Name)
            .WithDescription($"ErpLight job emission for {schedule.JobExecutor}")
            .UsingJobData(QuartzEmissionJob.ExecutorKey, schedule.JobExecutor)
            .UsingJobData(QuartzEmissionJob.ScheduleNameKey, schedule.Name)
            .UsingJobData(
                QuartzEmissionJob.TriggerExpressionKey,
                TriggerExpressionOf(schedule) ?? "adhoc");
        if (!string.IsNullOrEmpty(schedule.JobData))
        {
            builder = builder.UsingJobData(QuartzEmissionJob.JobDataKey, schedule.JobData);
        }

        return builder.Build();
    }

    /// <summary>
    /// Builds the Quartz trigger for one schedule: cron when
    /// <see cref="JobScheduleOptions.CronExpression"/> is set, otherwise a
    /// simple repeating interval from
    /// <see cref="JobScheduleOptions.IntervalSeconds"/>. Throws
    /// <see cref="ArgumentException"/> when neither is configured, and a
    /// <see cref="Quartz.SchedulerException"/>-derived parse error for an
    /// invalid cron expression.
    /// </summary>
    /// <param name="schedule">The schedule configuration.</param>
    /// <returns>The trigger.</returns>
    public static ITrigger BuildTrigger(JobScheduleOptions schedule)
    {
        var builder = TriggerBuilder.Create()
            .WithIdentity($"{schedule.Name}.trigger")
            .WithDescription(TriggerExpressionOf(schedule));

        if (!string.IsNullOrWhiteSpace(schedule.CronExpression))
        {
            builder = builder.WithCronSchedule(schedule.CronExpression);
        }
        else if (schedule.IntervalSeconds is int seconds && seconds > 0)
        {
            builder = builder.WithSimpleSchedule(x =>
                x.WithIntervalInSeconds(seconds).RepeatForever());
        }
        else
        {
            throw new ArgumentException(
                $"Job schedule '{schedule.Name}' needs either CronExpression or a positive IntervalSeconds",
                nameof(schedule));
        }

        return builder.Build();
    }

    private static string? TriggerExpressionOf(JobScheduleOptions schedule)
        => !string.IsNullOrWhiteSpace(schedule.CronExpression)
            ? schedule.CronExpression
            : schedule.IntervalSeconds is int seconds && seconds > 0 ? $"interval:{seconds}s" : null;
}
