namespace ERP.SharedKernel.Events.Outbox;

/// <summary>
/// Tuning for the outbox event bus and its dispatcher (TDS v2.0 §4.6,
/// milestone M8).
/// </summary>
public class OutboxOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether the background dispatcher
    /// polls and delivers messages. When false the dispatcher stays idle
    /// (local dev/test opt-out); the bus still persists events so nothing
    /// is lost. Default true.
    /// </summary>
    public bool AutoDispatch { get; set; } = true;

    /// <summary>
    /// Gets or sets the maximum number of messages claimed per dispatch
    /// cycle. Default 20.
    /// </summary>
    public int BatchSize { get; set; } = 20;

    /// <summary>
    /// Gets or sets the idle poll interval when no due messages are found.
    /// Default 5 seconds.
    /// </summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets or sets the number of delivery attempts before a message is
    /// parked as <see cref="OutboxMessageStatus.Failed"/>. Default 5.
    /// </summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>
    /// Gets or sets the base delay for exponential retry backoff
    /// (base * 2^(attempt - 1)). Default 10 seconds.
    /// </summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Gets or sets the upper bound for the retry backoff. Default 10
    /// minutes.
    /// </summary>
    public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromMinutes(10);
}
