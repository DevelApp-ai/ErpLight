namespace ERP.SharedKernel.Jobs;

/// <summary>
/// Tuning and schedule configuration for the timed-job substrate (TDS
/// v2.0 §4.7, milestone M12). The host binds this from the "Jobs"
/// configuration section and drives Quartz trigger registration from
/// <see cref="Schedules"/>.
/// </summary>
public class JobsOptions
{
    /// <summary>
    /// The configuration section name.
    /// </summary>
    public const string SectionName = "Jobs";

    /// <summary>
    /// Gets or sets a value indicating whether the dispatcher polls and
    /// executes pending jobs. When false the dispatcher stays idle (local
    /// dev/test opt-out); emission still records rows so nothing is lost.
    /// Default true (the host applies the outbox convention: off in
    /// Development unless explicitly enabled).
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the idle poll interval when no pending jobs are found.
    /// Default 5 seconds.
    /// </summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets or sets the maximum number of jobs claimed per dispatch cycle.
    /// Default 20.
    /// </summary>
    public int BatchSize { get; set; } = 20;

    /// <summary>
    /// Gets or sets the cron/interval schedules whose fires emit job rows.
    /// </summary>
    public List<JobScheduleOptions> Schedules { get; set; } = new();
}

/// <summary>
/// One named schedule (TDS v2.0 §4.7, milestone M12): a Quartz trigger
/// whose fires make the host emit one pending
/// <see cref="Job"/> row for the named executor. Either
/// <see cref="CronExpression"/> (takes precedence) or
/// <see cref="IntervalSeconds"/> must be set.
/// </summary>
public class JobScheduleOptions
{
    /// <summary>
    /// Gets or sets the schedule name — the Quartz job/trigger identity.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the executor identity the emitted jobs are dispatched
    /// to: the executor's IPluginClass name (e.g. "FinanceDunning") or its
    /// namespace.className form.
    /// </summary>
    public string JobExecutor { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Quartz cron expression (e.g. "0 0 2 * * ?" for
    /// 02:00 every night). Takes precedence over
    /// <see cref="IntervalSeconds"/>.
    /// </summary>
    public string? CronExpression { get; set; }

    /// <summary>
    /// Gets or sets a simple repeating interval in seconds.
    /// </summary>
    public int? IntervalSeconds { get; set; }

    /// <summary>
    /// Gets or sets the JSON payload handed to the executor with each
    /// emitted job.
    /// </summary>
    public string? JobData { get; set; }
}
