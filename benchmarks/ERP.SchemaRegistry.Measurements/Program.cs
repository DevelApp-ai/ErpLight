using System.Text.Json;
using ERP.SchemaRegistry;

namespace ERP.SchemaRegistry.Measurements;

/// <summary>
/// Measurement runner backing the M15 exit criterion "benchmark report
/// published" (ErpLight issue #61, TDS v3.0 section 5.6 item (f)): the host
/// validator leg of the validation-cost benchmark plus the registry serving
/// costs (composition and compilation). The database-scale items of section
/// 5.6 (expression indexes, GIN, ltree, rollups, RLS, and the pg_jsonschema
/// variant) need the seeded database on the experiment platform (local Z-13
/// via LocalWork or the test cluster) and are not measured here.
/// Usage: dotnet run --project benchmarks/ERP.SchemaRegistry.Measurements -- [quick|full] [outputDirectory]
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
            ["issue"] = "ErpLight#61 (M15 schema registry + composition engine, TDS v3.0 section 5.6 item (f))",
            ["mode"] = mode,
            ["startedAtUtc"] = DateTime.UtcNow.ToString("O"),
            ["runtime"] = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            ["os"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            ["processorCount"] = Environment.ProcessorCount,
            ["schemaRegistryPackageVersion"] = typeof(SchemaValidator).Assembly.GetName().Version?.ToString(),
            ["jsonSchemaNetVersion"] = typeof(Json.Schema.JsonSchema).Assembly.GetName().Version?.ToString(),
            ["scopeNotes"] = new[]
            {
                "Validation cost: the draft 2020-12 host validator leg of TDS v3.0 section 5.6 item (f); the pg_jsonschema database variant needs the seeded database on the experiment platform and is not measured by this suite.",
                "Database-scale items of section 5.6 (flex-field equality, GIN containment, ltree hierarchies, rollup tables, RLS overhead) belong to the experiment platform runs against a seeded database.",
                "Environment: shared CI runner with a virtualized CPU; absolute values indicate order of magnitude, and every raw run is included in this report."
            }
        };

        IMeasurementSuite[] suites =
        {
            new CompositionSuite(),
            new CompileSuite(),
            new ValidationSuite()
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
        var fileName = $"m15-schema-registry-{mode}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json";
        var outputPath = Path.Combine(outputDirectory, fileName);
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = false });
        await File.WriteAllTextAsync(outputPath, json);
        Console.WriteLine($"Wrote {json.Length} chars to {Path.GetFullPath(outputPath)}");
        Console.WriteLine(failedSuites == 0 ? "ALL SUITES OK" : failedSuites + " SUITE(S) FAILED");
        return failedSuites == 0 ? 0 : 1;
    }
}
