using System.Text.Json.Nodes;

namespace ERP.SchemaRegistry.Tests;

/// <summary>
/// Tests for the effective-schema inspector (TDS v3.0 section 12): layer
/// diffs, conflict traces with the correction workflow, and the report
/// artifact. The seeded-conflict demo doubles as the M15 exit-criterion
/// demonstration, code-side.
/// </summary>
public sealed class EffectiveSchemaInspectorTests
{
    private static JsonObject CoreSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["name"] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = 20
            },
            ["address"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["street"] = new JsonObject { ["type"] = "string" }
                }
            }
        },
        ["required"] = new JsonArray("name")
    };

    [Fact]
    public void LayerName_MapsAllLayers()
    {
        // Act and Assert
        Assert.Equal("Core (L0)", EffectiveSchemaInspector.LayerName(SchemaLayer.Core));
        Assert.Equal("Industry (L1)", EffectiveSchemaInspector.LayerName(SchemaLayer.Industry));
        Assert.Equal("Company (L2)", EffectiveSchemaInspector.LayerName(SchemaLayer.Company));
        Assert.Equal("User (L3)", EffectiveSchemaInspector.LayerName(SchemaLayer.User));
    }

    [Fact]
    public void LayerDiff_ListsChangesPerLayer()
    {
        // Arrange
        var industry = new OverlayDocument(
            SchemaLayer.Industry,
            "construction",
            "1.0.0",
            new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["certificateNo"] = new JsonObject { ["type"] = "string" }
                },
                ["required"] = new JsonArray("name")
            });
        var company = new OverlayDocument(
            SchemaLayer.Company,
            "eu-crm",
            "1.2.0",
            new JsonObject
            {
                ["description"] = "Company-flavored customer"
            });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), industry, company);

        // Assert
        var industryChanges = EffectiveSchemaInspector.LayerDiff(effective, SchemaLayer.Industry);
        Assert.Contains(industryChanges, change =>
            change.PropertyName == "certificateNo" && change.Keyword == "type");
        Assert.Contains(industryChanges, change =>
            change.PropertyName == "certificateNo" && change.OverlayName == "construction");

        var companyChanges = EffectiveSchemaInspector.LayerDiff(effective, SchemaLayer.Company);
        var entityChange = Assert.Single(companyChanges);
        Assert.Equal(string.Empty, entityChange.PropertyName);
        Assert.Equal("description", entityChange.Keyword);

        Assert.Empty(EffectiveSchemaInspector.LayerDiff(effective, SchemaLayer.User));
    }

    [Fact]
    public void TraceConflict_SuggestsBothCorrections()
    {
        // Arrange: seed the canonical merge conflict, a company overlay relaxing the core cap.
        var overlay = new OverlayDocument(
            SchemaLayer.Company,
            "eu-crm",
            "1.2.0",
            new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["name"] = new JsonObject { ["maxLength"] = 30 }
                }
            });
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);
        Assert.False(effective.IsValid);
        var conflict = Assert.Single(effective.Conflicts);

        // Act
        var trace = EffectiveSchemaInspector.TraceConflict(conflict);

        // Assert
        Assert.Equal("Company (L2) overlay 'eu-crm' v1.2.0", trace.OverlayDescription);
        Assert.Equal("properties/name/maxLength", trace.TargetPath);
        Assert.Equal(2, trace.Corrections.Count);

        var revert = trace.Corrections[0];
        Assert.Equal("revert-overlay", revert.Action);
        Assert.Equal("properties/name/maxLength", revert.TargetPath);
        Assert.Contains("eu-crm", revert.Description);

        var waiver = trace.Corrections[1];
        Assert.Equal("add-justified-override", waiver.Action);
        Assert.Contains("justified override", waiver.Description);
        Assert.Contains("properties/name/maxLength", waiver.Description);
    }

    [Fact]
    public void TraceConflict_NestedPath_ReconstructsFullPointer()
    {
        // Arrange: a nested retype conflict inside address.
        var overlay = new OverlayDocument(
            SchemaLayer.Company,
            "eu-crm",
            "1.2.0",
            new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["address"] = new JsonObject
                    {
                        ["properties"] = new JsonObject
                        {
                            ["street"] = new JsonObject { ["type"] = "integer" }
                        }
                    }
                }
            });
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);
        var conflict = Assert.Single(effective.Conflicts);

        // Act
        var trace = EffectiveSchemaInspector.TraceConflict(conflict);

        // Assert
        Assert.Equal("properties/address/properties/street/type", trace.TargetPath);
        Assert.Equal("properties/street/type", trace.Conflict.Keyword);
    }

    [Fact]
    public void ToReport_CarriesTheFullAuditTrail()
    {
        // Arrange
        var overlay = new OverlayDocument(
            SchemaLayer.Company,
            "eu-crm",
            "1.2.0",
            new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["name"] = new JsonObject { ["maxLength"] = 30 }
                }
            });
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Act
        var report = EffectiveSchemaInspector.ToReport(effective);

        // Assert
        Assert.False(report["valid"]!.GetValue<bool>());
        Assert.Equal(2, report["property-count"]!.GetValue<int>());
        Assert.Equal(1, report["conflict-count"]!.GetValue<int>());

        var conflicts = (JsonArray)report["conflicts"]!;
        var conflict = (JsonObject)conflicts[0]!;
        Assert.Equal("name", conflict["property"]!.GetValue<string>());
        Assert.Equal("Company (L2)", conflict["layer"]!.GetValue<string>());
        Assert.Equal("properties/name/maxLength", conflict["target-path"]!.GetValue<string>());

        var corrections = (JsonArray)conflict["corrections"]!;
        Assert.Equal(2, corrections.Count);

        var properties = (JsonArray)report["properties"]!;
        var name = (JsonObject)properties
            .Single(p => ((JsonObject)p!)["name"]!.GetValue<string>() == "name")!;
        Assert.Equal("Core (L0)", name["declared-by"]!.GetValue<string>());
    }

    [Fact]
    public void ToReport_IncludesAppliedOverridesAndValidState()
    {
        // Arrange: a justified override is honored and the composition is valid.
        var overlay = new OverlayDocument(
            SchemaLayer.User,
            "personal-view",
            "0.1.0",
            new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["name"] = new JsonObject { ["maxLength"] = 30 }
                }
            },
            new[]
            {
                new JustifiedOverride("properties/name/maxLength", "Wider display names", "larsbuch")
            });
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Act
        var report = EffectiveSchemaInspector.ToReport(effective);

        // Assert
        Assert.True(report["valid"]!.GetValue<bool>());
        Assert.Equal(0, report["conflict-count"]!.GetValue<int>());

        var applied = (JsonArray)report["applied-overrides"]!;
        var record = (JsonObject)applied[0]!;
        Assert.Equal("properties/name/maxLength", record["target-path"]!.GetValue<string>());
        Assert.Equal("personal-view", record["overlay"]!.GetValue<string>());
        Assert.Equal("larsbuch", record["author"]!.GetValue<string>());
    }
}
