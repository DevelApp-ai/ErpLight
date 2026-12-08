using System.Net;
using ERP.Host.Services.Resilience;
using Polly.CircuitBreaker;
using Polly.Timeout;
using Xunit;

namespace ERP.Host.Tests.Services;

/// <summary>
/// PRT-2 (#53): unit tests for <see cref="ResilienceHandler"/> /
/// <see cref="ResiliencePolicies"/> - retry on transient failures,
/// fail-fast on non-transient, circuit breaker opening, per-attempt timeout.
/// </summary>
public class ResilienceHandlerTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<int, CancellationToken, Task<HttpResponseMessage>> _responder;
        public int Calls;

        public StubHandler(Func<int, HttpResponseMessage> responder)
            : this((call, _) => Task.FromResult(responder(call)))
        {
        }

        public StubHandler(Func<int, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return _responder(Calls, cancellationToken);
        }
    }

    private static HttpClient CreateClient(StubHandler inner, int maxRetries = 2, int perAttemptTimeoutMs = 500, int failureThreshold = 3, int breakMs = 300)
    {
        var policy = ResiliencePolicies.CreateExternalCallPolicy(
            "test", maxRetries, TimeSpan.FromMilliseconds(perAttemptTimeoutMs), failureThreshold, TimeSpan.FromMilliseconds(breakMs));
        var handler = new ResilienceHandler(policy) { InnerHandler = inner };
        return new HttpClient(handler);
    }

    [Fact]
    public async Task SendAsync_RetriesOnTransient500_ThenSucceeds()
    {
        var inner = new StubHandler(call => call < 3
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : new HttpResponseMessage(HttpStatusCode.OK));
        var client = CreateClient(inner, maxRetries: 3);

        var response = await client.GetAsync("http://localhost/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, inner.Calls);
    }

    [Fact]
    public async Task SendAsync_ExhaustsRetries_ReturnsLastTransientResponse()
    {
        var inner = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var client = CreateClient(inner, maxRetries: 2);

        var response = await client.GetAsync("http://localhost/");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(3, inner.Calls); // 1 initial + 2 retries
    }

    [Fact]
    public async Task SendAsync_NonTransient400_FailsFastWithoutRetry()
    {
        var inner = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest));
        var client = CreateClient(inner, maxRetries: 3);

        var response = await client.GetAsync("http://localhost/");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(1, inner.Calls);
    }

    [Fact]
    public async Task SendAsync_HttpRequestException_IsRetried()
    {
        var inner = new StubHandler((call, _) => call < 2
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException("connection refused"))
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var client = CreateClient(inner, maxRetries: 2);

        var response = await client.GetAsync("http://localhost/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, inner.Calls);
    }

    [Fact]
    public async Task SendAsync_CircuitBreakerOpensAfterThreshold_AndBlocksCalls()
    {
        var inner = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var client = CreateClient(inner, maxRetries: 0, failureThreshold: 2, breakMs: 60000);

        await client.GetAsync("http://localhost/"); // failure 1
        await client.GetAsync("http://localhost/"); // failure 2 -> breaker opens

        await Assert.ThrowsAnyAsync<BrokenCircuitException>(() => client.GetAsync("http://localhost/")); // generic breaker throws BrokenCircuitException<HttpResponseMessage>
        Assert.Equal(2, inner.Calls); // the blocked call never reached the backend
    }

    [Fact]
    public async Task SendAsync_SlowBackend_TimesOutPerAttempt_AndRetries()
    {
        var inner = new StubHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var client = CreateClient(inner, maxRetries: 1, perAttemptTimeoutMs: 100, failureThreshold: 10, breakMs: 60000);

        await Assert.ThrowsAsync<TimeoutRejectedException>(() => client.GetAsync("http://localhost/"));
        Assert.Equal(2, inner.Calls); // 1 initial + 1 retry, each cut off at 100ms
    }
}
