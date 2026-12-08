using System.Diagnostics;
using ERP.Host.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ERP.Measurements.Suites;

/// <summary>
/// Issue #6 item 4: the plugin-dependent portion of host startup
/// (PluginManager.DiscoverAndLoadPluginsAsync) as a function of plugin count.
/// </summary>
public class PluginManagerStartupSuite : IMeasurementSuite
{
    public string Name => "plugin-manager-startup";

    public async Task<object> RunAsync(bool quick)
    {
        var counts = quick ? new[] { 1, 5 } : new[] { 1, 5, 10, 20 };
        var reps = quick ? 1 : 3;
        var scenarios = new List<object>();

        foreach (var count in counts)
        {
            var runs = new List<object>();
            for (var rep = 1; rep <= reps; rep++)
            {
                runs.Add(await RunOnceAsync(count, rep));
            }
            scenarios.Add(new Dictionary<string, object?>
            {
                ["pluginCount"] = count,
                ["runs"] = runs
            });
        }

        return new Dictionary<string, object?>
        {
            ["suite"] = Name,
            ["description"] = "Host startup measured as PluginManager.DiscoverAndLoadPluginsAsync over an increasing plugin count. Full host boot additionally includes PostgreSQL, OpenBao, and Zitadel wiring and is environment-bound.",
            ["scenarios"] = scenarios
        };
    }

    private static async Task<object> RunOnceAsync(int count, int rep)
    {
        var root = BenchDirs.Create("startup-" + count + "-" + rep);
        try
        {
            for (var i = 1; i <= count; i++)
            {
                PluginEmitter.EmitPlugin(Path.Combine(root, "P" + i), 500 + i);
            }

            using var loggerFactory = LoggerFactory.Create(_ => { });
            using var services = new ServiceCollection().BuildServiceProvider();
            using var configuration = new ConfigurationBuilder().Build();
            var manager = new PluginManager(loggerFactory.CreateLogger<PluginManager>(), services, configuration);

            var stopwatch = Stopwatch.StartNew();
            await manager.DiscoverAndLoadPluginsAsync(root);
            var totalMs = stopwatch.Elapsed.TotalMilliseconds;
            var loadedCount = manager.LoadedPlugins.Count;

            await manager.ShutdownAsync();

            return new Dictionary<string, object?>
            {
                ["run"] = rep,
                ["discoverAndLoadMs"] = Stats.Round(totalMs),
                ["loadedPlugins"] = loadedCount
            };
        }
        finally
        {
            BenchDirs.DeleteBestEffort(root);
        }
    }
}
