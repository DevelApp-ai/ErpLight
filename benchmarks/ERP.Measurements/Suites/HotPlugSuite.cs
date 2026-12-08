using System.Diagnostics;
using DevelApp.RuntimePluggableClassFactory.FilePlugin;
using ERP.SharedKernel.Contracts;
using DevelApp.Utility.Model;
using Microsoft.Extensions.DependencyInjection;

namespace ERP.Measurements.Suites;

/// <summary>
/// Issue #6 item 5: adding a plugin to a running host without restart, with a
/// timestamped transcript. Tests PluginWatcher auto-detection first, then the
/// documented manual RefreshPluginsAsync path.
/// </summary>
public class HotPlugSuite : IMeasurementSuite
{
    public string Name => "hot-plug";

    public async Task<object> RunAsync(bool quick)
    {
        var iterations = quick ? 1 : 3;
        var scenarios = new List<object>();
        for (var iteration = 1; iteration <= iterations; iteration++)
        {
            scenarios.Add(await RunIterationAsync(iteration));
        }

        return new Dictionary<string, object?>
        {
            ["suite"] = Name,
            ["description"] = "Hot-plug demonstration: a plugin DLL is dropped into the watched plugins directory while the host factory keeps running. The transcript records watcher detection, activation, and that the pre-existing plugin stays running. No host restart happens at any point.",
            ["scenarios"] = scenarios
        };
    }

    private static async Task<object> RunIterationAsync(int iteration)
    {
        using var host = BenchPluginHost.Create("hotplug-" + iteration);
        PluginEmitter.EmitPlugin(Path.Combine(host.Root, "P1"), 801);
        var (refreshSuccess, refreshCount) = await host.AllowAllDiscoveredAndRefreshAsync();
        var runningAtStart = host.Factory.GetInstance(PluginEmitter.ModuleFor(801), PluginEmitter.NameFor(801)) != null;

        var stagingRoot = BenchDirs.Create("hotplug-staging-" + iteration);
        try
        {
            var p2Path = PluginEmitter.EmitPlugin(Path.Combine(stagingRoot, "P2"), 802);
            host.Factory.AllowPlugin(PluginEmitter.ModuleFor(802), PluginEmitter.NameFor(802), new SemanticVersionNumber(1, 0, 0));

            var transcript = new List<object?>();
            var clock = Stopwatch.StartNew();
            void Mark(string message)
            {
                transcript.Add(new Dictionary<string, object?>
                {
                    ["atMs"] = Stats.Round(clock.Elapsed.TotalMilliseconds),
                    ["message"] = message
                });
            }

            Mark("iteration start, plugin 1 running");

            using var watcher = new PluginWatcher<IPluginModule>(host.Root, host.Factory);
            watcher.StartWatching();
            Mark("PluginWatcher started");

            Directory.CreateDirectory(Path.Combine(host.Root, "P2"));
            File.Copy(p2Path, Path.Combine(host.Root, "P2", PluginEmitter.NameFor(802) + ".dll"));
            Mark("plugin 2 dll dropped into watched directory");

            var autoDetected = false;
            var autoDetectMs = -1.0;
            var autoDeadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < autoDeadline)
            {
                if (host.Factory.GetInstance(PluginEmitter.ModuleFor(802), PluginEmitter.NameFor(802)) != null)
                {
                    autoDetected = true;
                    autoDetectMs = clock.Elapsed.TotalMilliseconds;
                    break;
                }
                await Task.Delay(250);
            }
            Mark(autoDetected ? "plugin 2 auto-detected without manual refresh" : "auto-detection window elapsed without plugin 2");

            var manualRefreshUsed = false;
            var activeMs = -1.0;
            if (!autoDetected)
            {
                var manualDeadline = DateTime.UtcNow.AddSeconds(30);
                while (DateTime.UtcNow < manualDeadline)
                {
                    await host.Factory.RefreshPluginsAsync();
                    if (host.Factory.GetInstance(PluginEmitter.ModuleFor(802), PluginEmitter.NameFor(802)) != null)
                    {
                        manualRefreshUsed = true;
                        activeMs = clock.Elapsed.TotalMilliseconds;
                        break;
                    }
                    await Task.Delay(1000);
                }
                Mark(manualRefreshUsed ? "plugin 2 active after manual RefreshPluginsAsync (no host restart)" : "plugin 2 never became active");
            }
            else
            {
                activeMs = autoDetectMs;
            }

            var p2Instance = host.Factory.GetInstance(PluginEmitter.ModuleFor(802), PluginEmitter.NameFor(802));
            var initializedMs = -1.0;
            var hotAddedActive = false;
            if (p2Instance != null)
            {
                var stopwatch = Stopwatch.StartNew();
                using var services = new ServiceCollection().BuildServiceProvider();
                await p2Instance.InitializeAsync(services);
                initializedMs = stopwatch.Elapsed.TotalMilliseconds;
                hotAddedActive = true;
                Mark("plugin 2 initialized and active");
            }

            var p1StillRunning = host.Factory.GetInstance(PluginEmitter.ModuleFor(801), PluginEmitter.NameFor(801)) != null;
            Mark("plugin 1 still running: " + p1StillRunning);

            watcher.StopWatching();

            return new Dictionary<string, object?>
            {
                ["iteration"] = iteration,
                ["runningAtStart"] = runningAtStart,
                ["initialRefreshSuccess"] = refreshSuccess,
                ["initialRefreshCount"] = refreshCount,
                ["watcherAutoDetected"] = autoDetected,
                ["autoDetectMs"] = autoDetectMs >= 0 ? Stats.Round(autoDetectMs) : null,
                ["manualRefreshUsed"] = manualRefreshUsed,
                ["hotAddedActiveMs"] = activeMs >= 0 ? Stats.Round(activeMs) : null,
                ["hotAddedPluginInitializedMs"] = initializedMs >= 0 ? Stats.Round(initializedMs) : null,
                ["hotAddedPluginActive"] = hotAddedActive,
                ["originalPluginStillRunning"] = p1StillRunning,
                ["transcript"] = transcript
            };
        }
        finally
        {
            BenchDirs.DeleteBestEffort(stagingRoot);
        }
    }
}
