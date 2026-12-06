using Microsoft.AspNetCore.Mvc.Testing;

namespace ERP.Host.Tests;

public class HostHealthIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public HostHealthIntegrationTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    /// <summary>
    /// A factory with the G4 anonymous-probe opt-in enabled (the same setting
    /// the Kubernetes Deployment sets via ERPLIGHT_ALLOW_ANONYMOUS_HEALTH_PROBES
    /// so kubelet probes work, TDS v2.0 §4.11 / milestone M13).
    /// </summary>
    private static WebApplicationFactory<Program> WithAnonymousProbes(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Health:AllowAnonymousProbes", "true"));

    [Fact]
    public async Task LiveEndpoint_RequiresAuthentication_ByDefault()
    {
        // G4: anonymous probe access is opt-in default-off.
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/health/live");

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task LiveEndpoint_ShouldReturnSuccess_WhenAnonymousProbesOptedIn()
    {
        using var client = WithAnonymousProbes(_factory).CreateClient();

        var response = await client.GetAsync("/health/live");

        Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task ReadyEndpoint_ShouldReturnServiceUnavailable_WhenNoPluginsLoaded()
    {
        using var client = WithAnonymousProbes(_factory).CreateClient();

        var response = await client.GetAsync("/health/ready");

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task AggregateHealthEndpoint_RequiresAuthentication_ByDefault()
    {
        // G4 applies to the aggregate view too.
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AggregateHealthEndpoint_ShouldReturnServiceUnavailable_WhenNoPluginsLoaded()
    {
        using var client = WithAnonymousProbes(_factory).CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Requests_ShouldIncludeCorrelationIdHeader()
    {
        using var client = WithAnonymousProbes(_factory).CreateClient();

        var response = await client.GetAsync("/health/live");

        Assert.True(response.Headers.Contains("X-Correlation-ID"));
        var correlationId = response.Headers.GetValues("X-Correlation-ID").SingleOrDefault();
        Assert.False(string.IsNullOrWhiteSpace(correlationId));
    }
}
