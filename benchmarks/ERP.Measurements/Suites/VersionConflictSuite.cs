using ERP.Host.Services;
using ERP.SharedKernel.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ERP.Measurements.Suites;

/// <summary>
/// Issue #6 item 6: dependency-conflict containment across per-plugin
/// AssemblyLoadContexts (two plugins with different private copies of the
/// same dependency library), plus the host-side SupportedPluginVersions
/// allowlist policy that gates which plugin versions load at all.
/// </summary>
public class VersionConflictSuite : IMeasurementSuite
{
    public string Name => "versioning-and-dependency-conflicts";

    public async Task<object> RunAsync(bool quick)
    {
        var scenarios = new List<object>
        {
            await DependencyConflictScenarioAsync(),
            await VersionPolicyScenarioAsync()
        };

        return new Dictionary<string, object?>
        {
            ["suite"] = Name,
            ["description"] = "Two plugins each carrying a private copy of the same dependency library at different versions run side by side in their own AssemblyLoadContexts, and the host SupportedPluginVersions policy rejects plugins outside the allowlist.",
            ["scenarios"] = scenarios
        };
    }

    private static async Task<object> DependencyConflictScenarioAsync()
    {
        using var host = BenchPluginHost.Create("version-conflict");
        var demoLibRoot1 = BenchDirs.Create("demolib-1");
        var demoLibRoot2 = BenchDirs.Create("demolib-2");
        try
        {
            var demoLib1 = PluginEmitter.EmitDemoLib(demoLibRoot1, "1.0.0");
            var demoLib2 = PluginEmitter.EmitDemoLib(demoLibRoot2, "2.0.0");

            var subA = Path.Combine(host.Root, "PluginA");
            var subB = Path.Combine(host.Root, "PluginB");
            PluginEmitter.EmitConflictPlugin(subA, "A", demoLib1);
            PluginEmitter.EmitConflictPlugin(subB, "B", demoLib2);
            File.Copy(demoLib1, Path.Combine(subA, "Bench.DemoLib.dll"));
            File.Copy(demoLib2, Path.Combine(subB, "Bench.DemoLib.dll"));

            var (refreshSuccess, refreshCount) = await host.AllowAllDiscoveredAndRefreshAsync();
            var pluginA = host.Factory.GetInstance("ErpLightBenchCA", "ConflictPluginA");
            var pluginB = host.Factory.GetInstance("ErpLightBenchCB", "ConflictPluginB");

            using var services = new ServiceCollection().BuildServiceProvider();
            var initA = pluginA == null ? "not instantiated" : await InitializeRecordAsync(pluginA, services);
            var initB = pluginB == null ? "not instantiated" : await InitializeRecordAsync(pluginB, services);
            var observedA = pluginA == null ? null : pluginA.GetType().GetProperty("ObservedDemoLibVersion")?.GetValue(pluginA) as string;
            var observedB = pluginB == null ? null : pluginB.GetType().GetProperty("ObservedDemoLibVersion")?.GetValue(pluginB) as string;

            return new Dictionary<string, object?>
            {
                ["scenario"] = "per-plugin-dependency-copies",
                ["refreshSuccess"] = refreshSuccess,
                ["refreshCount"] = refreshCount,
                ["pluginALoaded"] = pluginA != null,
                ["pluginBLoaded"] = pluginB != null,
                ["pluginAInitialize"] = initA,
                ["pluginBInitialize"] = initB,
                ["pluginAObservedDemoLibVersion"] = observedA,
                ["pluginBObservedDemoLibVersion"] = observedB,
                ["bothPluginsLoaded"] = pluginA != null && pluginB != null,
                ["conflictingVersionsResolvedIndependently"] = observedA == "1.0.0" && observedB == "2.0.0",
                ["notes"] = "Each plugin subfolder carries its own private Bench.DemoLib copy; the per-plugin AssemblyLoadContext resolves the local copy, so the two plugins run side by side with different versions of the same dependency."
            };
        }
        finally
        {
            BenchDirs.DeleteBestEffort(demoLibRoot1);
            BenchDirs.DeleteBestEffort(demoLibRoot2);
        }
    }

    private static async Task<string> InitializeRecordAsync(IPluginModule plugin, IServiceProvider services)
    {
        try
        {
            await plugin.InitializeAsync(services);
            return "ok";
        }
        catch (Exception ex)
        {
            return "failed: " + ex.GetType().Name + ": " + ex.Message;
        }
    }

    private static async Task<object> VersionPolicyScenarioAsync()
    {
        var root = BenchDirs.Create("version-policy");
        try
        {
            PluginEmitter.EmitPlugin(Path.Combine(root, "P1"), 811);
            PluginEmitter.EmitPlugin(Path.Combine(root, "P2"), 812);

            using var loggerFactory = LoggerFactory.Create(_ => { });
            using var services = new ServiceCollection().BuildServiceProvider();
            using var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PluginSettings:SupportedPluginVersions:0"] = "9.9.9"
            }).Build();
            var manager = new PluginManager(loggerFactory.CreateLogger<PluginManager>(), services, configuration);
            await manager.DiscoverAndLoadPluginsAsync(root);
            var loadedAfterReject = manager.LoadedPlugins.Count;
            await manager.ShutdownAsync();

            using var openConfiguration = new ConfigurationBuilder().Build();
            var openManager = new PluginManager(loggerFactory.CreateLogger<PluginManager>(), services, openConfiguration);
            await openManager.DiscoverAndLoadPluginsAsync(root);
            var loadedWithoutPolicy = openManager.LoadedPlugins.Count;
            await openManager.ShutdownAsync();

            return new Dictionary<string, object?>
            {
                ["scenario"] = "host-version-policy",
                ["policySupportedVersions"] = new[] { "9.9.9" },
                ["pluginsInDirectory"] = 2,
                ["loadedUnderPolicy"] = loadedAfterReject,
                ["policyRejectedAllPlugins"] = loadedAfterReject == 0,
                ["loadedWithoutPolicy"] = loadedWithoutPolicy,
                ["notes"] = "The host SupportedPluginVersions allowlist gates which plugin versions are instantiated at all; plugins outside the allowlist are logged and skipped without affecting the others."
            };
        }
        finally
        {
            BenchDirs.DeleteBestEffort(root);
        }
    }
}
