using ERP.Host.Data;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ERP.Host.Services;

/// <summary>
/// Readiness leg for the application database (TDS v2.0 §4.11, milestone M13).
/// The org-standard database is PostgreSQL (TDS §4.3); the check only verifies
/// reachability through the host's ApplicationDbContext - schema state is the
/// startup migration's job, not a health check's.
/// </summary>
public class DatabaseHealthCheck : IHealthCheck
{
    private readonly IServiceScopeFactory _scopeFactory;

    public DatabaseHealthCheck(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var canConnect = await dbContext.Database.CanConnectAsync(cancellationToken);

        return canConnect
            ? HealthCheckResult.Healthy("Application database is reachable.")
            : HealthCheckResult.Unhealthy("Application database is unreachable.");
    }
}
