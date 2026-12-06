using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace ERP.SharedKernel.Jobs;

/// <summary>
/// Job ledger row (TDS v2.0 §4.7, milestone M12) following the
/// PluginJobRunner JobExecutorModel pattern (org decision #89): job
/// identity, executor, JSON data, execution outcome, correlation and
/// schedule metadata on the row. ErpLight emits jobs (payment dunning,
/// reorder-point checks, report generation; star-schema ETL when the DMR
/// datawarehouse waves land) by enqueuing rows here — a Quartz fire in the
/// host emits one row, the <see cref="JobDispatcher"/> executes it via the
/// registered <see cref="IJobExecutor"/> plugin.
/// </summary>
[Index(nameof(CorrelationId))]
public class Job
{
    /// <summary>
    /// Gets or sets the unique id of the job row.
    /// </summary>
    [Key]
    public int JobId { get; set; }

    /// <summary>
    /// Gets or sets the time (UTC) the job was enqueued for processing.
    /// </summary>
    public DateTime Enqueued { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Gets or sets the time the job took to execute.
    /// </summary>
    public TimeSpan JobExecutionDuration { get; set; }

    /// <summary>
    /// Gets or sets the status of the job.
    /// </summary>
    public JobStatus JobStatus { get; set; } = JobStatus.Pending;

    /// <summary>
    /// Gets or sets the executor identity (IPluginClass name or
    /// namespace.className form) the job is dispatched to.
    /// </summary>
    public string? JobExecutor { get; set; }

    /// <summary>
    /// Gets or sets the JSON data of the job. May be updated with the
    /// returned job data after a successful execution.
    /// </summary>
    public string? JobData { get; set; }

    /// <summary>
    /// Gets or sets messages about the job execution (last log entry on
    /// success, the error message on failure).
    /// </summary>
    public string? JobExecutionMessage { get; set; }

    /// <summary>
    /// Gets or sets the correlation id shared across hosts (decision #89);
    /// also the OpenTelemetry trace attribute.
    /// </summary>
    [MaxLength(128)]
    public string? CorrelationId { get; set; }

    /// <summary>
    /// Gets or sets the host that emitted the job (e.g. "ERP.Host"). Null
    /// for manually created jobs.
    /// </summary>
    [MaxLength(256)]
    public string? EmittedBy { get; set; }

    /// <summary>
    /// Gets or sets the scheduler trigger identity (Quartz trigger key).
    /// Null for manually submitted jobs.
    /// </summary>
    [MaxLength(450)]
    public string? TriggerId { get; set; }

    /// <summary>
    /// Gets or sets the scheduling expression (cron or interval) for
    /// trigger-driven jobs. Null for manually submitted jobs.
    /// </summary>
    [MaxLength(256)]
    public string? TriggerExpression { get; set; }

    /// <summary>
    /// Gets or sets the next scheduled fire time (UTC) of the emitting
    /// trigger — schedule metadata on the row (TDS §4.7), informational
    /// for the dispatcher.
    /// </summary>
    public DateTime? NextFireAtUtc { get; set; }

    /// <summary>
    /// Gets or sets the time (UTC) of the last outcome; paired with
    /// <see cref="JobExecutionMessage"/>/<see cref="JobExecutionDuration"/>
    /// this is the "last outcome" of the monitoring contract.
    /// </summary>
    public DateTime? LastOutcomeAtUtc { get; set; }
}
