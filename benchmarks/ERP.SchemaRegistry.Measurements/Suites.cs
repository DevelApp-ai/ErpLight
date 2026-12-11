using System.Diagnostics;
using System.Text.Json.Nodes;
using ERP.SchemaRegistry;

namespace ERP.SchemaRegistry.Measurements;

/// <summary>
/// Composition cost (TDS v3.0 section 12): how long the
/// most-restrictive-wins engine takes to merge a core schema with overlay
/// documents, as a function of property count and overlay count.
/// </summary>
public sealed class CompositionSuite : IMeasurementSuite
{
    public string Name => "composition";

    public Task<object> RunAsync(bool quick)
    {
        var propertyCount = quick ? 20 : 200;
        var runs = quick ? 10 : 30;
        var core = SyntheticSchemas.Core(propertyCount);
        var industry = new OverlayDocument(
            SchemaLayer.Industry, "construction", "1.0.0",
            SyntheticSchemas.TighteningOverlay("construction", "1.0.0", propertyCount / 10, 50));
        var companyTightening = new OverlayDocument(
            SchemaLayer.Company, "acme", "1.0.0",
            SyntheticSchemas.TighteningOverlay("acme", "1.0.0", propertyCount / 10, 40));
        var companyAdditive = new OverlayDocument(
            SchemaLayer.Company, "acme", "1.0.0",
            SyntheticSchemas.AdditiveOverlay("acme-extra", "1.0.0", propertyCount / 10));

        var coreAlone = new Dictionary<string, object?> { ["overlays"] = 0 };
        var coreIndustry = new Dictionary<string, object?> { ["overlays"] = 1 };
        var coreThreeOverlays = new Dictionary<string, object?> { ["overlays"] = 3 };

        for (var run = 0; run < runs; run++)
        {
            coreAlone["compose" + run] = Timing.Milliseconds(
                () => CompositionEngine.Compose(core));
            coreIndustry["compose" + run] = Timing.Milliseconds(
                () => CompositionEngine.Compose(core, industry));
            coreThreeOverlays["compose" + run] = Timing.Milliseconds(
                () => CompositionEngine.Compose(core, industry, companyTightening, companyAdditive));
        }

        SummarizeRuns(coreAlone, runs);
        SummarizeRuns(coreIndustry, runs);
        SummarizeRuns(coreThreeOverlays, runs);

        var composed = CompositionEngine.Compose(core, industry, companyTightening, companyAdditive);
        return Task.FromResult<object>(new Dictionary<string, object?>
        {
            ["suite"] = Name,
            ["propertyCount"] = propertyCount,
            ["runs"] = runs,
            ["coreAlone"] = coreAlone,
            ["coreIndustry"] = coreIndustry,
            ["coreThreeOverlays"] = coreThreeOverlays,
            ["conflictFree"] = composed.IsValid,
            ["attributionEntries"] = composed.Attribution.Count
        });
    }

    private static void SummarizeRuns(Dictionary<string, object?> scenario, int runs)
    {
        var samples = new List<double>();
        for (var run = 0; run < runs; run++)
        {
            samples.Add((double)scenario["compose" + run]!);
            scenario.Remove("compose" + run);
        }

        scenario["composeMs"] = Stats.Summarize(samples);
    }
}

/// <summary>
/// Compilation cost (TDS v3.0 section 4.4): the build-once price of the
/// draft 2020-12 pipeline per effective schema, before the evaluate-many
/// phase.
/// </summary>
public sealed class CompileSuite : IMeasurementSuite
{
    public string Name => "compile";

    public Task<object> RunAsync(bool quick)
    {
        var propertyCount = quick ? 20 : 200;
        var runs = quick ? 3 : 10;
        var core = SyntheticSchemas.Core(propertyCount);
        var industry = new OverlayDocument(
            SchemaLayer.Industry, "construction", "1.0.0",
            SyntheticSchemas.TighteningOverlay("construction", "1.0.0", propertyCount / 10, 50));
        var coreAlone = CompositionEngine.Compose(core);
        var coreIndustry = CompositionEngine.Compose(core, industry);

        var singleSamples = new List<double>();
        var overlaySamples = new List<double>();
        for (var run = 0; run < runs; run++)
        {
            singleSamples.Add(Timing.Milliseconds(() => SchemaValidator.Compile(coreAlone)));
            overlaySamples.Add(Timing.Milliseconds(() => SchemaValidator.Compile(coreIndustry)));
        }

        return Task.FromResult<object>(new Dictionary<string, object?>
        {
            ["suite"] = Name,
            ["propertyCount"] = propertyCount,
            ["runs"] = runs,
            ["coreAloneCompileMs"] = Stats.Summarize(singleSamples),
            ["coreIndustryCompileMs"] = Stats.Summarize(overlaySamples)
        });
    }
}

/// <summary>
/// Validation cost per write (TDS v3.0 section 5.6 item (f), host validator
/// leg): warm validate latency for valid and violating documents, the
/// derived per-second throughput, and the cold serving path (compose,
/// compile, then validate) a cache miss pays.
/// </summary>
public sealed class ValidationSuite : IMeasurementSuite
{
    public string Name => "validation-cost-per-write";

    public Task<object> RunAsync(bool quick)
    {
        var propertyCount = 20;
        var samples = quick ? 200 : 1000;
        var core = SyntheticSchemas.Core(propertyCount);
        var industry = new OverlayDocument(
            SchemaLayer.Industry, "construction", "1.0.0",
            SyntheticSchemas.TighteningOverlay("construction", "1.0.0", propertyCount / 10, 50));
        var effective = CompositionEngine.Compose(core, industry);
        var compiled = SchemaValidator.Compile(effective);

        var validDocument = SyntheticSchemas.ValidDocument(propertyCount);
        var invalidDocument = SyntheticSchemas.InvalidDocument(propertyCount);

        // Warmup so JIT costs do not pollute the samples.
        for (var warmup = 0; warmup < 50; warmup++)
        {
            compiled.Validate(validDocument);
            compiled.Validate(invalidDocument);
        }

        var validSamples = new List<double>();
        var invalidSamples = new List<double>();
        var validOutcome = compiled.Validate(validDocument);
        var invalidOutcome = compiled.Validate(invalidDocument);
        for (var sample = 0; sample < samples; sample++)
        {
            validSamples.Add(Timing.Milliseconds(() => compiled.Validate(validDocument)));
            invalidSamples.Add(Timing.Milliseconds(() => compiled.Validate(invalidDocument)));
        }

        var validStats = Stats.Summarize(validSamples);
        var invalidStats = Stats.Summarize(invalidSamples);
        var validMean = (double)(validStats["mean"] ?? 0.0);
        var invalidMean = (double)(invalidStats["mean"] ?? 0.0);

        // The cold serving path a cache miss pays: compose, compile, then
        // validate one document.
        var cold = Timing.Milliseconds(() =>
        {
            var coldEffective = CompositionEngine.Compose(core, industry);
            SchemaValidator.Compile(coldEffective).Validate(validDocument);
        });

        return Task.FromResult<object>(new Dictionary<string, object?>
        {
            ["suite"] = Name,
            ["propertyCount"] = propertyCount,
            ["samples"] = samples,
            ["validDocument"] = validStats,
            ["invalidDocument"] = invalidStats,
            ["validDocsPerSecond"] = validMean > 0 ? Math.Round(1000 / validMean, 1) : null,
            ["invalidDocsPerSecond"] = invalidMean > 0 ? Math.Round(1000 / invalidMean, 1) : null,
            ["coldComposeCompileValidateMs"] = Stats.Round(cold),
            ["validOutcomeIsValid"] = validOutcome.IsValid,
            ["invalidOutcomeIsValid"] = invalidOutcome.IsValid,
            ["invalidIssueCount"] = invalidOutcome.Issues.Count
        });
    }
}
