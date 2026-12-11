using System.Diagnostics;
using System.Text.Json.Nodes;

namespace ERP.SchemaRegistry.Measurements;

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
/// Stopwatch helper: runs <paramref name="operation"/> and returns its
/// elapsed milliseconds.
/// </summary>
internal static class Timing
{
    public static double Milliseconds(Action operation)
    {
        var stopwatch = Stopwatch.StartNew();
        operation();
        stopwatch.Stop();
        return stopwatch.Elapsed.TotalMilliseconds;
    }
}

/// <summary>
/// Builds the synthetic schemas every suite measures against: a core
/// document with <paramref name="propertyCount"/> properties, and overlay
/// documents that tighten bounds and add properties, all fully annotated
/// so the drift gate would pass them.
/// </summary>
internal static class SyntheticSchemas
{
    public static JsonObject Core(int propertyCount)
    {
        var properties = new JsonObject();
        for (var index = 0; index < propertyCount; index++)
        {
            properties["field" + index] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = 100,
                ["x-erplight.data-owner"] = "product-team",
            };
        }

        return new JsonObject
        {
            ["$id"] = "https://erplight.develapp.ai/schemas/Products/Product/1.0.0",
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray("field0"),
        };
    }

    public static JsonObject TighteningOverlay(string name, string version, int propertyCount, int maxLength)
    {
        var properties = new JsonObject();
        for (var index = 0; index < propertyCount; index++)
        {
            properties["field" + index] = new JsonObject { ["maxLength"] = maxLength };
        }

        return new JsonObject
        {
            ["properties"] = properties,
            ["$comment"] = name + " " + version,
        };
    }

    public static JsonObject AdditiveOverlay(string name, string version, int propertyCount)
    {
        var properties = new JsonObject();
        for (var index = 0; index < propertyCount; index++)
        {
            properties["added" + index] = new JsonObject
            {
                ["type"] = "string",
                ["x-erplight.data-owner"] = "product-team",
            };
        }

        return new JsonObject
        {
            ["properties"] = properties,
            ["$comment"] = name + " " + version,
        };
    }

    public static JsonObject ValidDocument(int propertyCount)
    {
        var document = new JsonObject();
        for (var index = 0; index < propertyCount; index++)
        {
            document["field" + index] = "value-" + index;
        }

        return document;
    }

    public static JsonObject InvalidDocument(int propertyCount)
    {
        // field0 must satisfy required and maxLength 100; a long value breaks
        // maxLength, producing a violation with a JSON-Pointer path.
        var document = ValidDocument(propertyCount);
        document["field0"] = new string('x', 120);
        return document;
    }
}
