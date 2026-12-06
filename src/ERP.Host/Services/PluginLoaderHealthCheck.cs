using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

namespace ERP.Host.Services;

/// <summary>
/// Liveness leg for the plugin loader (TDS v2.0 §4.11, milestone M13).
/// DB-free by design: it verifies that the configured plugins directory
/// resolves and exists - a broken PVC mount or a mis-set
/// ERPLIGHT_PLUGIN_DIRECTORY fails loudly here instead of surfacing only as a
/// silent "no plugins loaded" on readiness. An EMPTY directory is healthy:
/// "no modules staged yet" is a valid state, reported on /health/ready.
/// </summary>
public class PluginLoaderHealthCheck : IHealthCheck
{
    private readonly PluginManager _pluginManager;
    private readonly string _pluginsDirectory;

    public PluginLoaderHealthCheck(
        PluginManager pluginManager,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        _pluginManager = pluginManager;
        _pluginsDirectory = PluginDirectoryResolver.Resolve(configuration, environment.ContentRootPath);
    }

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(_pluginsDirectory))
        {
            return Task.FromResult(HealthCheckResult.Unhealthy(
                $"Plugins directory is missing: {_pluginsDirectory}"));
        }

        var data = new Dictionary<string, object>
        {
            ["PluginsDirectory"] = _pluginsDirectory,
            ["LoadedPlugins"] = _pluginManager.LoadedPlugins.Count
        };

        return Task.FromResult(HealthCheckResult.Healthy(
            "Plugin loader is ready (plugin count is a readiness concern, not liveness).",
            data));
    }
}
