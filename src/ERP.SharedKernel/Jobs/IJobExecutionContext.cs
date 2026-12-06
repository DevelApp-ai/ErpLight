namespace ERP.SharedKernel.Jobs;

/// <summary>
/// Blessed job execution context contract (TDS v2.0 §4.7, milestone M12;
/// org decision DevelApp-Repo-Global #89, derived from Taskhandler TDS
/// §8B.2). Mirrors PluginJobRunner's IJobExecutionContext (v1.0.13) so
/// executor plugins receive the same context shape on this host.
/// <para>
/// The context carries job identity, correlation, scheduling metadata and
/// host-provided properties, plus cancellation and a simple execution log.
/// </para>
/// </summary>
public interface IJobExecutionContext
{
    /// <summary>
    /// Gets the unique id of the job (portable job record id; the host
    /// decides representation — ErpLight uses the job ledger row id).
    /// </summary>
    string JobId { get; }

    /// <summary>
    /// Gets the correlation id shared across hosts. A job emitted by one
    /// host and executed by another carries the same value (and the same
    /// trace attribute when instrumented with OpenTelemetry).
    /// </summary>
    string CorrelationId { get; }

    /// <summary>
    /// Gets the plugin identity the job is dispatched to (the executor's
    /// IPluginClass name, or its namespace.className form).
    /// </summary>
    string JobExecutorName { get; }

    /// <summary>
    /// Gets the name of the host that emitted the job (e.g. "ERP.Host").
    /// Null/empty for locally created jobs.
    /// </summary>
    string EmittedBy { get; }

    /// <summary>
    /// Gets the scheduler trigger identity (Quartz trigger key). Null/empty
    /// for manually submitted jobs.
    /// </summary>
    string TriggerId { get; }

    /// <summary>
    /// Gets the scheduling expression (cron or interval) when the job is
    /// trigger-driven. Null/empty for manually submitted jobs.
    /// </summary>
    string TriggerExpression { get; }

    /// <summary>
    /// Gets the UTC time the job was enqueued.
    /// </summary>
    DateTimeOffset EnqueuedAtUtc { get; }

    /// <summary>
    /// Gets the cancellation token for cooperative cancellation.
    /// </summary>
    CancellationToken CancellationToken { get; }

    /// <summary>
    /// Gets the host-provided properties (resolved tokens, gateway handles,
    /// inputs). Never carry secrets in clear text; reference credential
    /// store keys instead.
    /// </summary>
    IDictionary<string, string> Properties { get; }

    /// <summary>
    /// Gets the simple execution log; the plugin appends messages, the host
    /// persists them.
    /// </summary>
    IJobExecutionLog Log { get; }
}

/// <summary>
/// Minimal execution log contract: the plugin appends messages, the host
/// persists/forwards them (database column, telemetry).
/// </summary>
public interface IJobExecutionLog
{
    /// <summary>
    /// Appends a message to the execution log.
    /// </summary>
    /// <param name="message">The message.</param>
    void Add(string message);

    /// <summary>
    /// Gets a read-only view of the logged messages in order.
    /// </summary>
    IReadOnlyList<string> Messages { get; }
}
