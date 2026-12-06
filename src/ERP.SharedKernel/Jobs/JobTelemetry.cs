using System.Diagnostics;

namespace ERP.SharedKernel.Jobs;

/// <summary>
/// OpenTelemetry emission point for the ErpLight job substrate (TDS v2.0
/// §4.7, milestone M12; org decision DevelApp-Repo-Global #89, PJR-3).
/// Aligned with PluginJobRunner's JobTelemetry: the SAME source name and
/// tag keys as <c>DevelApp.PluginJobRunner</c> so a job emitted by one
/// host and executed by another links into one trace regardless of which
/// substrate executed it. No OpenTelemetry package dependency:
/// System.Diagnostics.ActivitySource is the OpenTelemetry-compatible
/// emission API in the BCL.
/// </summary>
public static class JobTelemetry
{
    /// <summary>
    /// The activity source name — identical to PluginJobRunner's (PJR-3),
    /// so both substrates feed one tracer registration.
    /// </summary>
    public const string ActivitySourceName = "DevelApp.PluginJobRunner";

    /// <summary>
    /// The activity name for a job execution span.
    /// </summary>
    public const string ActivityNameJobExecution = "DevelApp.PluginJobRunner.JobExecution";

    /// <summary>
    /// Tag key: the job id (stable wire contract, PJR-3).
    /// </summary>
    public const string TagJobId = "pjr.job.job_id";

    /// <summary>
    /// Tag key: the correlation id (stable wire contract, PJR-3).
    /// </summary>
    public const string TagCorrelationId = "pjr.job.correlation_id";

    /// <summary>
    /// Tag key: the executor identity (stable wire contract, PJR-3).
    /// </summary>
    public const string TagJobExecutor = "pjr.job.executor";

    /// <summary>
    /// Tag key: the trigger identity (stable wire contract, PJR-3).
    /// </summary>
    public const string TagTriggerId = "pjr.job.trigger_id";

    /// <summary>
    /// Tag key: the emitting host (stable wire contract, PJR-3).
    /// </summary>
    public const string TagEmittedBy = "pjr.job.emitted_by";

    /// <summary>
    /// The activity source instance.
    /// </summary>
    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);

    /// <summary>
    /// Starts a job-execution activity tagged with the job identity.
    /// Returns null when no listener is attached (standard Activity
    /// semantics), so callers must null-check before disposing.
    /// </summary>
    /// <param name="jobId">The job id.</param>
    /// <param name="correlationId">The correlation id.</param>
    /// <param name="jobExecutorName">The executor identity.</param>
    /// <param name="triggerId">The trigger identity, if any.</param>
    /// <param name="emittedBy">The emitting host, if any.</param>
    /// <returns>The started activity, or null when no listener is attached.</returns>
    public static Activity? StartJobActivity(
        string jobId,
        string correlationId,
        string jobExecutorName,
        string? triggerId = null,
        string? emittedBy = null)
    {
        var activity = ActivitySource.StartActivity(ActivityNameJobExecution, ActivityKind.Internal);
        if (activity is not null)
        {
            activity.SetTag(TagJobId, jobId ?? string.Empty);
            activity.SetTag(TagCorrelationId, correlationId ?? string.Empty);
            activity.SetTag(TagJobExecutor, jobExecutorName ?? string.Empty);
            if (!string.IsNullOrEmpty(triggerId))
            {
                activity.SetTag(TagTriggerId, triggerId);
            }

            if (!string.IsNullOrEmpty(emittedBy))
            {
                activity.SetTag(TagEmittedBy, emittedBy);
            }
        }

        return activity;
    }
}
