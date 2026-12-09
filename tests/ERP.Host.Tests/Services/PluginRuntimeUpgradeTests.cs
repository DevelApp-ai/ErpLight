using DevelApp.RuntimePluggableClassFactory;
using DevelApp.RuntimePluggableClassFactory.FilePlugin;
using DevelApp.RuntimePluggableClassFactory.Security;
using DevelApp.Utility.Model;
using ERP.Host.Services;
using ERP.SharedKernel.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Test plugin module used to verify RuntimePluggableClassFactory 2.1.25 discovery,
/// security validation, unloading and hot-swap watching (milestone M2, issue #14).
/// Public and non-abstract so FilePluginLoader can instantiate it from the test assembly.
/// </summary>
public class Rpcf22TestPluginModule : IPluginModule
{
    public IdentifierString Name => "Rpcf22TestPlugin";
    public NamespaceString Module => "ErpLightTests";
    public string? Description => "Test plugin for the RPCF 2.1.25 upgrade";
    public SemanticVersionNumber Version => new SemanticVersionNumber(1, 0, 0);

    public string ModuleId => "erplight.tests.rpcf22";
    public string DisplayName => "RPCF 2.1.25 Test Plugin";

    public void ConfigureServices(IServiceCollection services) { }
    public void Configure(IApplicationBuilder app) { }
    public Task InitializeAsync(IServiceProvider serviceProvider) => Task.CompletedTask;
    public Task ShutdownAsync() => Task.CompletedTask;
    public Task<HealthStatus> CheckHealthAsync() => Task.FromResult(HealthStatus.Healthy);
}

/// <summary>
/// Covers the RPCF 2.0.1 to 2.1.25 upgrade in ErpLight: security validator wiring on
/// FilePluginLoader, (Success, Count) refresh result, unload APIs on the loader,
/// PluginWatcher lifecycle, and end-to-end loading through PluginManager.
/// </summary>
public class PluginRuntimeUpgradeTests : IDisposable
{
    private readonly string _pluginDir;

    public PluginRuntimeUpgradeTests()
    {
        _pluginDir = Path.Combine(Path.GetTempPath(), "erplight-m2-" + Guid.NewGuid().ToString("N"));
        // FilePluginLoader scans SUBfolders of the plugin root, one collectible ALC per subfolder.
        // Only the test assembly is copied: its dependencies (SharedKernel, RPCF Interface,
        // DevelApp.Utility) must resolve from the Default ALC so plugin types stay assignable
        // to the host's IPluginModule (same pattern as the real plugins' Private=false references).
        var subfolder = Path.Combine(_pluginDir, "Rpcf22TestPlugin");
        Directory.CreateDirectory(subfolder);
        var output = Path.GetDirectoryName(typeof(Rpcf22TestPluginModule).Assembly.Location)!;
        File.Copy(Path.Combine(output, "ERP.Host.Tests.dll"), Path.Combine(subfolder, "ERP.Host.Tests.dll"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_pluginDir, recursive: true); } catch { /* temp dir cleanup is best effort */ }
    }

    private (FilePluginLoader<IPluginModule> loader, PluginClassFactory<IPluginModule> factory) CreateFactory()
    {
        var securitySettings = new PluginSecuritySettings();
        securitySettings.AddTrustedPath(_pluginDir);
        var validator = new DefaultPluginSecurityValidator(securitySettings);
        var loader = new FilePluginLoader<IPluginModule>(new Uri(_pluginDir), validator);
        var factory = new PluginClassFactory<IPluginModule>(loader);
        // RPCF 2.1.25: only allowlisted plugins are loaded by RefreshPluginsAsync
        factory.AllowPlugin("ErpLightTests", "Rpcf22TestPlugin", new SemanticVersionNumber(1, 0, 0));
        return (loader, factory);
    }

    [Fact]
    public async Task RefreshPluginsAsync_reports_success_and_discovers_test_plugin()
    {
        var (_, factory) = CreateFactory();

        var result = await factory.RefreshPluginsAsync();

        Assert.True(result.Success);
        Assert.True(result.Count >= 1);
        var possible = (await factory.GetPossiblePlugins()).ToList();
        Assert.Contains(possible, p => p.pluginName == "Rpcf22TestPlugin" && p.moduleName == "ErpLightTests");
    }

    [Fact]
    public async Task GetInstance_returns_test_plugin_instance()
    {
        var (_, factory) = CreateFactory();
        await factory.RefreshPluginsAsync();

        var instance = factory.GetInstance("ErpLightTests", "Rpcf22TestPlugin");

        Assert.NotNull(instance);
        Assert.Equal("erplight.tests.rpcf22", instance!.ModuleId);
    }

    [Fact]
    public async Task SecurityValidator_rejects_missing_file_and_accepts_trusted_assembly()
    {
        var securitySettings = new PluginSecuritySettings();
        securitySettings.AddTrustedPath(_pluginDir);
        var validator = new DefaultPluginSecurityValidator(securitySettings);

        var missing = await validator.ValidateAssemblyAsync(Path.Combine(_pluginDir, "does-not-exist.dll"));
        Assert.False(missing.IsValid);

        var trusted = await validator.ValidateAssemblyAsync(Path.Combine(_pluginDir, "Rpcf22TestPlugin", "ERP.Host.Tests.dll"));
        Assert.True(trusted.IsValid);
    }

    [Fact]
    public async Task Unload_apis_do_not_throw_after_load()
    {
        var (loader, factory) = CreateFactory();
        await factory.RefreshPluginsAsync();
        Assert.NotNull(factory.GetInstance("ErpLightTests", "Rpcf22TestPlugin"));

        // UnloadPlugin returns false when the assembly was not loaded in a tracked
        // collectible context; the contract is that it must not throw.
        loader.UnloadPlugin(_pluginDir);
        loader.UnloadAllPlugins();

        Assert.True(true);
    }

    [Fact]
    public async Task PluginWatcher_can_start_and_stop()
    {
        var (_, factory) = CreateFactory();
        await factory.RefreshPluginsAsync();

        using (var watcher = new PluginWatcher<IPluginModule>(_pluginDir, factory))
        {
            watcher.StartWatching();
            await Task.Delay(100);
            watcher.StopWatching();
        }

        Assert.True(true);
    }

    [Fact]
    public async Task PluginManager_loads_plugins_from_directory_with_security_validator()
    {
        using var loggerFactory = LoggerFactory.Create(_ => { });
        var logger = loggerFactory.CreateLogger<PluginManager>();
        using var serviceProvider = new ServiceCollection().BuildServiceProvider();
        var configuration = new ConfigurationBuilder().Build();
        var manager = new PluginManager(logger, serviceProvider, configuration);

        await manager.DiscoverAndLoadPluginsAsync(_pluginDir);

        Assert.Contains(manager.LoadedPlugins, p => p.ModuleId == "erplight.tests.rpcf22");
        await manager.ShutdownAsync();
    }
}
