using System.Diagnostics;
using System.Runtime.Loader;
using ERP.SharedKernel.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace ERP.Measurements.Suites;

/// <summary>
/// Issue #6 item 1: plugin discovery and load latency per plugin and
/// AssemblyLoadContext overhead as the plugin count scales (1/5/10/20),
/// including unload timing and a plugin assembly leak check.
/// </summary>
public class PluginLoadSuite : IMeasurementSuite
{
    public string Name => "plugin-load-scaling";

    public async Task<object> RunAsync(bool quick)
    {
        var counts = quick ? new[] { 1, 5 } : new[] { 1, 5, 10, 20 };
        var reps = quick ? 1 : 5;
        var scenarios = new List<object>();

        foreach (var count in counts)
        {
            var runs = new List<object>();
            for (var rep = 1; rep <= reps; rep++)
            {
                runs.Add(await RunOnceAsync(count, rep, unloadCheck: rep == reps));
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
            ["description"] = "Discovery, load, and instantiate timings for synthetic RPCF plugins at scale, plus ALC deltas, unload time, and a plugin assembly leak check after unload.",
            ["scenarios"] = scenarios
        };
    }

    private static async Task<object> RunOnceAsync(int count, int rep, bool unloadCheck)
    {
        using var host = BenchPluginHost.Create("load-" + count + "-" + rep);
        for (var i = 1; i <= count; i++)
        {
            PluginEmitter.EmitPlugin(Path.Combine(host.Root, "P" + i), i);
        }

        var baselineAlc = AssemblyLoadContext.AllAlcs.Count();

        var stopwatch = Stopwatch.StartNew();
        var possible = (await host.Factory.GetPossiblePlugins()).ToList();
        var discoveryMs = stopwatch.Elapsed.TotalMilliseconds;

        stopwatch.Restart();
        foreach (var p in possible)
        {
            host.Factory.AllowPlugin(p.moduleName.ToString(), p.pluginName.ToString(), p.version);
        }
        var allowListMs = stopwatch.Elapsed.TotalMilliseconds;

        stopwatch.Restart();
        var refresh = await host.Factory.RefreshPluginsAsync();
        var loadMs = stopwatch.Elapsed.TotalMilliseconds;

        stopwatch.Restart();
        var instantiated = new List<IPluginModule>();
        var failed = 0;
        using (var services = new ServiceCollection().BuildServiceProvider())
        {
            foreach (var p in possible)
            {
                var instance = host.Factory.GetInstance(p.moduleName.ToString(), p.pluginName.ToString());
                if (instance == null)
                {
                    failed++;
                    continue;
                }
                await instance.InitializeAsync(services);
                instantiated.Add(instance);
            }
        }
        var instantiateMs = stopwatch.Elapsed.TotalMilliseconds;
        var loadedCount = instantiated.Count;

        var alcDeltaAfterLoad = AssemblyLoadContext.AllAlcs.Count() - baselineAlc;

        double? unloadMs = null;
        int? alcDeltaAfterUnload = null;
        int? weakRefsAlive = null;
        if (unloadCheck)
        {
            var weakRefs = instantiated.Select(i => new WeakReference(i.GetType().Assembly)).ToList();
            instantiated.Clear();
            stopwatch.Restart();
            host.Loader.UnloadAllPlugins();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            unloadMs = Stats.Round(stopwatch.Elapsed.TotalMilliseconds);
            alcDeltaAfterUnload = AssemblyLoadContext.AllAlcs.Count() - baselineAlc;
            weakRefsAlive = weakRefs.Count(r => r.IsAlive);
        }

        return new Dictionary<string, object?>
        {
            ["run"] = rep,
            ["discoveryMs"] = Stats.Round(discoveryMs),
            ["allowListMs"] = Stats.Round(allowListMs),
            ["loadMs"] = Stats.Round(loadMs),
            ["refreshSuccess"] = refresh.Success,
            ["refreshCount"] = refresh.Count,
            ["instantiateMs"] = Stats.Round(instantiateMs),
            ["instantiatedCount"] = loadedCount,
            ["instantiationFailures"] = failed,
            ["instantiationFailureEvents"] = host.InstantiationFailures.Count,
            ["alcDeltaAfterLoad"] = alcDeltaAfterLoad,
            ["unloadMs"] = unloadMs,
            ["alcDeltaAfterUnload"] = alcDeltaAfterUnload,
            ["pluginAssemblyWeakRefsAliveAfterUnload"] = weakRefsAlive
        };
    }
}
