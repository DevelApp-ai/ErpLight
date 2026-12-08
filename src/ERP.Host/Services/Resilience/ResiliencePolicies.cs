using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Polly;
using Polly.Timeout;

namespace ERP.Host.Services.Resilience;

/// <summary>
/// PRT-2 (#53): the shared Polly policy for outbound external calls:
/// per-attempt timeout (innermost), circuit breaker, then retry with
/// exponential backoff + jitter (outermost). One policy instance per
/// backend, so each dependency gets its own circuit breaker state.
/// </summary>
public static class ResiliencePolicies
{
    public const int DefaultMaxRetries = 3;
    public static readonly TimeSpan DefaultPerAttemptTimeout = TimeSpan.FromSeconds(10);
    public const int DefaultFailureThreshold = 5;
    public static readonly TimeSpan DefaultBreakDuration = TimeSpan.FromSeconds(30);

    /// <summary>408, 429 and 5xx are transient; everything else fails fast.</summary>
    public static bool IsTransient(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.RequestTimeout
        || (int)response.StatusCode == 429
        || response.StatusCode >= HttpStatusCode.InternalServerError;

    public static IAsyncPolicy<HttpResponseMessage> CreateExternalCallPolicy(
        string backend,
        int maxRetries = DefaultMaxRetries,
        TimeSpan? perAttemptTimeout = null,
        int failureThreshold = DefaultFailureThreshold,
        TimeSpan? breakDuration = null,
        ILogger? logger = null)
    {
        var log = logger ?? NullLogger.Instance;
        var timeout = perAttemptTimeout ?? DefaultPerAttemptTimeout;
        var breakFor = breakDuration ?? DefaultBreakDuration;

        var builder = Policy<HttpResponseMessage>
            .Handle<HttpRequestException>()
            .Or<TimeoutRejectedException>()
            .OrResult(IsTransient);

        var retry = builder.WaitAndRetryAsync(
            maxRetries,
            attempt => TimeSpan.FromMilliseconds(200 * Math.Pow(2, attempt - 1))
                + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 100)),
            onRetry: (outcome, delay, attempt, _) =>
            {
                // The failed response must not leak; the retry re-sends.
                outcome.Result?.Dispose();
                log.LogWarning(
                    "External call to {Backend} failed on attempt {Attempt}/{MaxRetries} ({Reason}); retrying in {DelayMs}ms",
                    backend, attempt, maxRetries + 1,
                    outcome.Exception?.Message ?? outcome.Result?.StatusCode.ToString() ?? "unknown",
                    delay.TotalMilliseconds);
            });

        var circuitBreaker = builder.CircuitBreakerAsync(
            failureThreshold,
            breakFor,
            onBreak: (outcome, breakDelay) => log.LogError(
                "Circuit breaker for {Backend} OPEN for {BreakMs}ms ({Reason})",
                backend, breakDelay.TotalMilliseconds,
                outcome.Exception?.Message ?? outcome.Result?.StatusCode.ToString() ?? "unknown"),
            onReset: () => log.LogInformation("Circuit breaker for {Backend} reset", backend),
            onHalfOpen: () => log.LogInformation("Circuit breaker for {Backend} half-open; trial call", backend));

        var timeoutPolicy = Policy.TimeoutAsync<HttpResponseMessage>(timeout, TimeoutStrategy.Pessimistic);

        // retry (outermost) -> circuit breaker -> per-attempt timeout (innermost)
        return Policy.WrapAsync(retry, circuitBreaker, timeoutPolicy);
    }
}
