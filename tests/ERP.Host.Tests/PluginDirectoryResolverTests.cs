using ERP.Host.Services;
using Microsoft.Extensions.Configuration;

namespace ERP.Host.Tests;

public class PluginDirectoryResolverTests : IDisposable
{
    private readonly string _contentRoot;
    private readonly string? _savedEnvironmentVariable;

    public PluginDirectoryResolverTests()
    {
        _contentRoot = Path.Combine(Path.GetTempPath(), "erplight-resolver-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_contentRoot);
        _savedEnvironmentVariable = Environment.GetEnvironmentVariable(PluginDirectoryResolver.EnvironmentVariable);
    }

    private static IConfiguration ConfigurationWith(string? pluginDirectory) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [PluginDirectoryResolver.ConfigurationKey] = pluginDirectory
            })
            .Build();

    [Fact]
    public void Default_IsContentRootRelativePlugins_AndAlwaysAbsolute()
    {
        var resolved = PluginDirectoryResolver.Resolve(ConfigurationWith(null), _contentRoot);

        Assert.Equal(Path.GetFullPath(Path.Combine(_contentRoot, "plugins")), resolved);
        Assert.True(Path.IsPathRooted(resolved));
    }

    [Fact]
    public void RelativeConfigValue_IsJoinedOntoTheContentRoot()
    {
        var resolved = PluginDirectoryResolver.Resolve(ConfigurationWith("modules/finance"), _contentRoot);

        Assert.Equal(Path.GetFullPath(Path.Combine(_contentRoot, "modules/finance")), resolved);
    }

    [Fact]
    public void AbsoluteConfigValue_IsKept_AndNormalized()
    {
        var absolute = Path.Combine(_contentRoot, "staged-plugins");
        var resolved = PluginDirectoryResolver.Resolve(ConfigurationWith(absolute), _contentRoot);

        Assert.Equal(Path.GetFullPath(absolute), resolved);
    }

    [Fact]
    public void EnvironmentVariable_WinsOverConfig()
    {
        var configured = Path.Combine(_contentRoot, "from-config");
        var fromEnv = Path.Combine(_contentRoot, "from-env");
        Environment.SetEnvironmentVariable(PluginDirectoryResolver.EnvironmentVariable, fromEnv);
        try
        {
            var resolved = PluginDirectoryResolver.Resolve(ConfigurationWith(configured), _contentRoot);

            Assert.Equal(Path.GetFullPath(fromEnv), resolved);
        }
        finally
        {
            Environment.SetEnvironmentVariable(PluginDirectoryResolver.EnvironmentVariable, _savedEnvironmentVariable);
        }
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(PluginDirectoryResolver.EnvironmentVariable, _savedEnvironmentVariable);
        try
        {
            Directory.Delete(_contentRoot, recursive: true);
        }
        catch (IOException)
        {
            // Temp cleanup is best-effort.
        }
    }
}
