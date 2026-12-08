using Polly;

namespace ERP.Host.Services.Resilience;

/// <summary>
/// PRT-2 (#53): DelegatingHandler that runs every outbound call through the
/// shared external-call policy (per-attempt timeout, retry with exponential
/// backoff + jitter, circuit breaker). Register one handler per named
/// client so each backend keeps its own circuit-breaker state.
/// </summary>
public sealed class ResilienceHandler : DelegatingHandler
{
    private readonly IAsyncPolicy<HttpResponseMessage> _policy;

    public ResilienceHandler(IAsyncPolicy<HttpResponseMessage> policy)
    {
        _policy = policy;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => _policy.ExecuteAsync(ct => base.SendAsync(request, ct), cancellationToken);
}
