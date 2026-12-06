namespace ERP.SharedKernel.Jobs;

/// <summary>
/// Default concrete implementation of <see cref="IJobExecutionContext"/>
/// (mirrors PluginJobRunner's JobExecutionContext). Hosts may provide
/// their own implementation; this one is sufficient for the dispatcher and
/// for unit tests of plugin executors.
/// </summary>
public class JobExecutionContext : IJobExecutionContext
{
    private readonly List<string> _messages = new();
    private IJobExecutionLog? _log;

    /// <summary>
    /// Initializes a new instance of the <see cref="JobExecutionContext"/>
    /// class (parameterless, for serializers/tests).
    /// </summary>
    public JobExecutionContext()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="JobExecutionContext"/>
    /// class.
    /// </summary>
    /// <param name="jobId">The job id.</param>
    /// <param name="correlationId">The correlation id.</param>
    /// <param name="jobExecutorName">The executor identity.</param>
    /// <param name="emittedBy">The emitting host name, if any.</param>
    /// <param name="triggerId">The trigger identity, if any.</param>
    /// <param name="triggerExpression">The schedule expression, if any.</param>
    /// <param name="enqueuedAtUtc">The enqueue time (defaults to now).</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public JobExecutionContext(
        string jobId,
        string correlationId,
        string jobExecutorName,
        string? emittedBy = null,
        string? triggerId = null,
        string? triggerExpression = null,
        DateTimeOffset? enqueuedAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        JobId = jobId;
        CorrelationId = correlationId;
        JobExecutorName = jobExecutorName;
        EmittedBy = emittedBy ?? string.Empty;
        TriggerId = triggerId ?? string.Empty;
        TriggerExpression = triggerExpression ?? string.Empty;
        EnqueuedAtUtc = enqueuedAtUtc ?? DateTimeOffset.UtcNow;
        CancellationToken = cancellationToken;
    }

    /// <inheritdoc />
    public string JobId { get; set; } = string.Empty;

    /// <inheritdoc />
    public string CorrelationId { get; set; } = string.Empty;

    /// <inheritdoc />
    public string JobExecutorName { get; set; } = string.Empty;

    /// <inheritdoc />
    public string EmittedBy { get; set; } = string.Empty;

    /// <inheritdoc />
    public string TriggerId { get; set; } = string.Empty;

    /// <inheritdoc />
    public string TriggerExpression { get; set; } = string.Empty;

    /// <inheritdoc />
    public DateTimeOffset EnqueuedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <inheritdoc />
    public CancellationToken CancellationToken { get; set; } = CancellationToken.None;

    /// <inheritdoc />
    public IDictionary<string, string> Properties { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <inheritdoc />
    public IJobExecutionLog Log => _log ??= new DefaultJobExecutionLog(_messages);

    private sealed class DefaultJobExecutionLog : IJobExecutionLog
    {
        private readonly List<string> _messages;

        public DefaultJobExecutionLog(List<string> messages)
        {
            _messages = messages;
        }

        public void Add(string message)
        {
            if (!string.IsNullOrEmpty(message))
            {
                _messages.Add(message);
            }
        }

        public IReadOnlyList<string> Messages => _messages;
    }
}
