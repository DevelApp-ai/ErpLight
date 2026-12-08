using System.Diagnostics;
using System.Runtime.Loader;
using ERP.Host.Services;
using ERP.SharedKernel.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ERP.Measurements.Suites;

/// <summary>
/// Issue #6 item 2: a failing plugin cannot corrupt the host (constructor
/// failure via RPCF, InitializeAsync failure via PluginManager), plus unload
/// and assembly-leak verification.
/// </summary>
public class IsolationSuite : IMeasurementSuite
{
    public string Name => "isolation-correctness";

    public async Task<object> RunAsync(bool quick)
    {
        var scenarios = new List<object>
        {
            await CtorThrowingPluginScenarioAsync(),
            await InitThrowingPluginScenarioAsync(),
            await UnloadLeakScenarioAsync(quick ? 5 : 10)
        };

        return new Dictionary<string, object?>
        {
            ["suite"] = Name,
            ["description"] = "Verifies that a plugin whose constructor or InitializeAsync throws cannot corrupt the host, that the RPCF failure event fires, and that unloading releases plugin assemblies without leaks.",
            ["scenarios"] = scenarios
        };
    }

    private static async Task<object> CtorThrowingPluginScenarioAsync()
    {
        using var host = BenchPluginHost.Create("iso-ctor");
        PluginEmitter.EmitCtorThrowingPlugin(Path.Combine(host.Root, "Bad"));
        PluginEmitter.EmitPlugin(Path.Combine(host.Root, "Good1"), 601);
        PluginEmitter.EmitPlugin(Path.Combine(host.Root, "Good2"), 602);
        PluginEmitter.EmitPlugin(Path.Combine(host.Root, "Good3"), 603);

        var (refreshSuccess, refreshCount) = await host.AllowAllDiscoveredAndRefreshAsync();

        var loadedGood = 0;
        foreach (var index in new[] { 601, 602, 603 })
        {
            if (host.Factory.GetInstance(PluginEmitter.ModuleFor(index), PluginEmitter.NameFor(index)) != null)
            {
                loadedGood++;
            }
        }
        var badInstantiationFailed = host.Factory.GetInstance(PluginEmitter.ModuleFor(901), PluginEmitter.NameFor(901)) == null;

        return new Dictionary<string, object?>
        {
            ["scenario"] = "constructor-throwing-plugin",
            ["refreshSuccess"] = refreshSuccess,
            ["refreshCount"] = refreshCount,
            ["healthyPluginsLoaded"] = loadedGood,
            ["expectedHealthyPlugins"] = 3,
            ["badPluginGetInstanceReturnedNull"] = badInstantiationFailed,
            ["instantiationFailureEvents"] = host.InstantiationFailures.Count,
            ["failureEvents"] = host.InstantiationFailures,
            ["hostStillFunctional"] = loadedGood == 3 && badInstantiationFailed
        };
    }

    private static async Task<object> InitThrowingPluginScenarioAsync()
    {
        var root = BenchDirs.Create("iso-init");
        try
        {
            PluginEmitter.EmitInitThrowingPlugin(Path.Combine(root, "Bad"));
            PluginEmitter.EmitPlugin(Path.Combine(root, "Good1"), 611);
            PluginEmitter.EmitPlugin(Path.Combine(root, "Good2"), 612);
            PluginEmitter.EmitPlugin(Path.Combine(root, "Good3"), 613);

            using var loggerFactory = LoggerFactory.Create(_ => { });
            using var services = new ServiceCollection().BuildServiceProvider();
            using var configuration = new ConfigurationBuilder().Build();
            var manager = new PluginManager(loggerFactory.CreateLogger<PluginManager>(), services, configuration);

            var stopwatch = Stopwatch.StartNew();
            await manager.DiscoverAndLoadPluginsAsync(root);
            var elapsedMs = stopwatch.Elapsed.TotalMilliseconds;

            var loadedIds = manager.LoadedPlugins.Select(p => p.ModuleId).OrderBy(id => id, StringComparer.Ordinal).ToList();
            var healthyRegistered = loadedIds.Count(id => id != "bench.plugin902");
            await manager.ShutdownAsync();

            return new Dictionary<string, object?>
            {
                ["scenario"] = "initialize-throwing-plugin",
                ["discoverAndLoadMs"] = Stats.Round(elapsedMs),
                ["registeredPlugins"] = loadedIds.Count,
                ["registeredModuleIds"] = loadedIds,
                ["healthyPluginsRegistered"] = healthyRegistered,
                ["notes"] = "PluginManager registers a plugin before calling InitializeAsync and catches init exceptions, so the failing plugin stays registered while the host continues; the three healthy plugins load regardless."
            };
        }
        finally
        {
            BenchDirs.DeleteBestEffort(root);
        }
    }

    private static async Task<object> UnloadLeakScenarioAsync(int count)
    {
        using var host = BenchPluginHost.Create("iso-unload");
        for (var i = 1; i <= count; i++)
        {
            PluginEmitter.EmitPlugin(Path.Combine(host.Root, "P" + i), 700 + i);
        }
        var baselineCollectibleAlc = AssemblyLoadContext.AllAlcs.Count(a => a.IsCollectible);
        await host.AllowAllDiscoveredAndRefreshAsync();

        var instances = new List<IPluginModule>();
        for (var i = 1; i <= count; i++)
        {
            var instance = host.Factory.GetInstance(PluginEmitter.ModuleFor(700 + i), PluginEmitter.NameFor(700 + i));
            if (instance != null)
            {
                instances.Add(instance);
            }
        }
        var weakRefs = instances.Select(i => new WeakReference(i.GetType().Assembly)).ToList();
        var collectibleAfterLoad = AssemblyLoadContext.AllAlcs.Count(a => a.IsCollectible);
        instances.Clear();

        var stopwatch = Stopwatch.StartNew();
        host.Loader.UnloadAllPlugins();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var unloadMs = stopwatch.Elapsed.TotalMilliseconds;

        var collectibleAfterUnload = AssemblyLoadContext.AllAlcs.Count(a => a.IsCollectible);
        var weakRefsAlive = weakRefs.Count(r => r.IsAlive);

        return new Dictionary<string, object?>
        {
            ["scenario"] = "unload-and-leak-check",
            ["pluginCount"] = count,
            ["instantiated"] = weakRefs.Count,
            ["collectibleAlcBaseline"] = baselineCollectibleAlc,
            ["collectibleAlcAfterLoad"] = collectibleAfterLoad,
            ["collectibleAlcAfterUnload"] = collectibleAfterUnload,
            ["unloadMs"] = Stats.Round(unloadMs),
            ["pluginAssemblyWeakRefsAliveAfterUnload"] = weakRefsAlive,
            ["assembliesLeaked"] = weakRefsAlive > 0
        };
    }
}
