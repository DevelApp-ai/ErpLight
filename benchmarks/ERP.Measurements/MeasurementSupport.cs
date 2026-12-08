using DevelApp.RuntimePluggableClassFactory;
using DevelApp.RuntimePluggableClassFactory.FilePlugin;
using DevelApp.RuntimePluggableClassFactory.Security;
using ERP.SharedKernel.Contracts;

namespace ERP.Measurements;

/// <summary>
/// A measurement suite producing a JSON-serializable record.
/// </summary>
public interface IMeasurementSuite
{
    string Name { get; }

    Task<object> RunAsync(bool quick);
}

/// <summary>
/// Small statistics helpers for raw run samples.
/// </summary>
internal static class Stats
{
    public static double Round(double value) => Math.Round(value, 3);

    public static Dictionary<string, object?> Summarize(IReadOnlyList<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        return new Dictionary<string, object?>
        {
            ["count"] = values.Count,
            ["min"] = Round(sorted[0]),
            ["mean"] = Round(values.Average()),
            ["p50"] = Round(Percentile(sorted, 0.50)),
            ["p95"] = Round(Percentile(sorted, 0.95)),
            ["max"] = Round(sorted[^1])
        };
    }

    private static double Percentile(double[] sorted, double fraction)
    {
        if (sorted.Length == 1)
        {
            return sorted[0];
        }
        var position = fraction * (sorted.Length - 1);
        var lower = (int)Math.Floor(position);
        var upper = Math.Min(lower + 1, sorted.Length - 1);
        var weight = position - lower;
        return sorted[lower] + (sorted[upper] - sorted[lower]) * weight;
    }
}

/// <summary>
/// Temp directory helpers for the synthetic plugin trees.
/// </summary>
internal static class BenchDirs
{
    public static string Create(string label)
    {
        var dir = Path.Combine(Path.GetTempPath(), "erplight-bench-" + label + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void DeleteBestEffort(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // temp directory cleanup is best effort
        }
    }
}

/// <summary>
/// Counts AssemblyLoadContexts via reflection. A netstandard2.0 shim of
/// System.Runtime.Loader can win resolution in this project graph (both at
/// compile time and at runtime), so the real corelib type is looked up
/// explicitly. When the metric is unavailable, counts come back as null and
/// suites record alcMetricsAvailable=false instead of failing.
/// </summary>
internal static class AlcCounter
{
    private static readonly System.Reflection.PropertyInfo? AllAlcsProperty = FindAllAlcsProperty();

    public static bool Available => AllAlcsProperty != null;

    private static System.Reflection.PropertyInfo? FindAllAlcsProperty()
    {
        var contextType = typeof(object).Assembly.GetType("System.Runtime.Loader.AssemblyLoadContext");
        return contextType?.GetProperty("AllAlcs", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
    }

    private static List<object> All()
    {
        if (AllAlcsProperty == null)
        {
            throw new InvalidOperationException("ALC metrics are not available");
        }
        var value = AllAlcsProperty.GetValue(null);
        if (value is not System.Collections.IEnumerable enumerable)
        {
            throw new InvalidOperationException("AssemblyLoadContext.AllAlcs did not return an enumerable");
        }
        return enumerable.Cast<object>().ToList();
    }

    public static int? Count() => AllAlcsProperty == null ? null : All().Count;

    public static int? CountCollectible()
    {
        if (AllAlcsProperty == null)
        {
            return null;
        }
        return All().Count(a =>
        {
            var property = a.GetType().GetProperty("IsCollectible");
            return property != null && property.GetValue(a) is bool isCollectible && isCollectible;
        });
    }
}

/// <summary>
/// A FilePluginLoader plus PluginClassFactory pair over a temp plugin root,
/// wired with the same security validator and allowlist flow as the host.
/// </summary>
internal sealed class BenchPluginHost : IDisposable
{
    public string Root { get; }

    public FilePluginLoader<IPluginModule> Loader { get; }

    public PluginClassFactory<IPluginModule> Factory { get; }

    public List<string> InstantiationFailures { get; } = new();

    private BenchPluginHost(string root, FilePluginLoader<IPluginModule> loader, PluginClassFactory<IPluginModule> factory)
    {
        Root = root;
        Loader = loader;
        Factory = factory;
    }

    public static BenchPluginHost Create(string label)
    {
        var root = BenchDirs.Create(label);
        var securitySettings = new PluginSecuritySettings();
        securitySettings.AddTrustedPath(root);
        var validator = new DefaultPluginSecurityValidator(securitySettings);
        var loader = new FilePluginLoader<IPluginModule>(new Uri(root), validator);
        var factory = new PluginClassFactory<IPluginModule>(loader);
        var host = new BenchPluginHost(root, loader, factory);
        factory.PluginInstantiationFailed += (_, args) => host.InstantiationFailures.Add(
            args == null ? "null" : args.ModuleName + "." + args.PluginName + ": " + args.Exception?.GetType().Name + ": " + args.Exception?.Message);
        return host;
    }

    public async Task<(bool Success, int Count)> AllowAllDiscoveredAndRefreshAsync()
    {
        var possible = await Factory.GetPossiblePlugins();
        foreach (var p in possible)
        {
            Factory.AllowPlugin(p.moduleName.ToString(), p.pluginName.ToString(), p.version);
        }
        var result = await Factory.RefreshPluginsAsync();
        return (result.Success, result.Count);
    }

    public void Dispose() => BenchDirs.DeleteBestEffort(Root);
}
