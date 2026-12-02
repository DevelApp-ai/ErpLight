using System.Net;
using ERP.SharedKernel.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ERP.Host.Services.OpenBao;

/// <summary>
/// Readiness health check for OpenBao: GET /v1/sys/health (unauthenticated by
/// design, like Vault). 200 = sealed-and-active Healthy; 429 = standby/unsealed
/// Degraded; anything else Unhealthy. Registered only when OpenBao:Enabled is
/// true (TDS v2.0 §4.2, milestone M3; CloudSphereAcademy OpenBaoHealthCheck pattern).
/// </summary>
public class OpenBaoHealthCheck : IHealthCheck
{
    private readonly HttpClient _httpClient;
    private readonly OpenBaoOptions _options;

    public OpenBaoHealthCheck(HttpClient httpClient, OpenBaoOptions options)
    {
        _httpClient = httpClient;
        _options = options;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.Address))
        {
            return HealthCheckResult.Unhealthy("OpenBao:Address is not configured");
        }

        try
        {
            using var response = await _httpClient.GetAsync(
                _options.Address.TrimEnd('/') + "/v1/sys/health", cancellationToken);

            return response.StatusCode switch
            {
                HttpStatusCode.OK => HealthCheckResult.Healthy("OpenBao active"),
                (HttpStatusCode)429 => HealthCheckResult.Degraded("OpenBao standby (unsealed, not active)"),
                (HttpStatusCode)473 => HealthCheckResult.Degraded("OpenBao disaster-recovery standby"),
                (HttpStatusCode)501 => HealthCheckResult.Degraded("OpenBao not initialized"),
                (HttpStatusCode)503 => HealthCheckResult.Unhealthy("OpenBao sealed"),
                _ => HealthCheckResult.Unhealthy($"OpenBao health endpoint returned {(int)response.StatusCode}")
            };
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("OpenBao unreachable", ex);
        }
    }
}
