using System.Text.Json;
using ERP.Measurements.Suites;

namespace ERP.Measurements;

/// <summary>
/// Measurement runner backing the quantitative claims for ErpLight issue #6
/// (measurements for the modular-monolith-plugin-architecture article in
/// DevelApp-ai/Research-article-builder). Emits a JSON report with raw
/// per-run numbers. See docs/measurements/README.md.
/// Usage: dotnet run --project benchmarks/ERP.Measurements -- [quick|full] [outputDirectory]
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var mode = args.Length > 0 && args[0].Equals("quick", StringComparison.OrdinalIgnoreCase) ? "quick" : "full";
        var outputDirectory = args.Length > 1 ? args[1] : "measurements-results";
        var quick = mode == "quick";

        var meta = new Dictionary<string, object?>
        {
            ["repo"] = "DevelApp-ai/ErpLight",
            ["issue"] = "ErpLight#6 (measurements for the modular-monolith-plugin-architecture article)",
            ["mode"] = mode,
            ["startedAtUtc"] = DateTime.UtcNow.ToString("O"),
            ["runtime"] = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            ["os"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            ["osArchitecture"] = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),
            ["processArchitecture"] = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            ["processorCount"] = Environment.ProcessorCount,
            ["machineName"] = Environment.MachineName,
            ["sharedKernelVersion"] = typeof(ERP.SharedKernel.Contracts.IPluginModule).Assembly.GetName().Version?.ToString(),
            ["runtimePluggableClassFactoryVersion"] = typeof(DevelApp.RuntimePluggableClassFactory.PluginClassFactory<ERP.SharedKernel.Contracts.IPluginModule>).Assembly.GetName().Version?.ToString(),
            ["scopeNotes"] = new[]
            {
                "Event bus: in-process leg only (EventPublisher with DI-resolved IEventHandler subscribers); the PostgreSQL-backed outbox leg is not measured by this suite.",
                "Startup: the plugin-dependent portion of host startup (PluginManager discovery and load) as a function of plugin count; full host boot also includes PostgreSQL, OpenBao, and Zitadel wiring and is environment-bound.",
                "Environment: shared CI runner with a virtualized CPU; absolute values indicate order of magnitude, and every raw run is included in this report."
            }
        };

        IMeasurementSuite[] suites =
        {
            new PluginLoadSuite(),
            new PluginManagerStartupSuite(),
            new IsolationSuite(),
            new EventBusSuite(),
            new HotPlugSuite(),
            new VersionConflictSuite()
        };

        var suiteResults = new List<object>();
        var failedSuites = 0;
        foreach (var suite in suites)
        {
            Console.WriteLine($"=== {suite.Name} ===");
            try
            {
                var started = DateTime.UtcNow;
                var result = await suite.RunAsync(quick);
                var elapsed = DateTime.UtcNow - started;
                var record = (Dictionary<string, object?>)result;
                record["status"] = "ok";
                record["wallClockSeconds"] = Math.Round(elapsed.TotalSeconds, 3);
                suiteResults.Add(record);
                Console.WriteLine($"    completed in {elapsed.TotalSeconds:F1}s");
            }
            catch (Exception ex)
            {
                failedSuites++;
                suiteResults.Add(new Dictionary<string, object?>
                {
                    ["suite"] = suite.Name,
                    ["status"] = "failed",
                    ["error"] = ex.ToString()
                });
                Console.WriteLine($"    FAILED: {ex.Message}");
            }
        }

        meta["finishedAtUtc"] = DateTime.UtcNow.ToString("O");

        var report = new Dictionary<string, object?>
        {
            ["meta"] = meta,
            ["suites"] = suiteResults
        };

        Directory.CreateDirectory(outputDirectory);
        var fileName = $"issue6-{mode}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json";
        var outputPath = Path.Combine(outputDirectory, fileName);
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = false });
        await File.WriteAllTextAsync(outputPath, json);
        Console.WriteLine($"Wrote {json.Length} chars to {Path.GetFullPath(outputPath)}");
        Console.WriteLine(failedSuites == 0 ? "ALL SUITES OK" : failedSuites + " SUITE(S) FAILED");
        return failedSuites == 0 ? 0 : 1;
    }
}
