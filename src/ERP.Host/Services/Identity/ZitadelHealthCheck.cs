using System.Text.Json;
using ERP.SharedKernel.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ERP.Host.Services.Identity;

/// <summary>
/// Readiness health check for Zitadel: fetches the OIDC discovery document from
/// the in-cluster address (when set) or the public authority and requires an
/// issuer in the response. Registered only when Zitadel:Authority is configured
/// (TDS v2.0 §4.2, milestone M3; CloudSphereAcademy ZitadelHealthCheck pattern).
/// </summary>
public class ZitadelHealthCheck : IHealthCheck
{
    private readonly HttpClient _httpClient;
    private readonly ZitadelOptions _options;

    public ZitadelHealthCheck(HttpClient httpClient, ZitadelOptions options)
    {
        _httpClient = httpClient;
        _options = options;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured)
        {
            return HealthCheckResult.Healthy("Zitadel not configured (local mode)");
        }

        var metadataBase = (!string.IsNullOrWhiteSpace(_options.InClusterAddress)
            ? _options.InClusterAddress
            : _options.Authority).TrimEnd('/');

        try
        {
            using var response = await _httpClient.GetAsync(
                metadataBase + "/.well-known/openid-configuration", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return HealthCheckResult.Unhealthy($"Zitadel discovery document returned {(int)response.StatusCode}");
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (document.RootElement.TryGetProperty("issuer", out var issuer)
                && !string.IsNullOrWhiteSpace(issuer.GetString()))
            {
                return HealthCheckResult.Healthy("Zitadel discovery document reachable");
            }

            return HealthCheckResult.Degraded("Zitadel discovery document has no issuer");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Zitadel discovery document unreachable", ex);
        }
    }
}
