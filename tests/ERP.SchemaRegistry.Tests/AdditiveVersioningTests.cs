using System.Text.Json.Nodes;

namespace ERP.SchemaRegistry.Tests;

/// <summary>Tests for additive-only schema evolution (TDS v3.0 sections 4.3 and 11).</summary>
public sealed class AdditiveVersioningTests
{
    [Theory]
    [InlineData("1.2.3", 1, 2, 3)]
    [InlineData("0.0.0", 0, 0, 0)]
    public void Parse_AcceptsWellFormedVersions(string text, int major, int minor, int patch)
    {
        // Act
        var version = SchemaVersion.Parse(text);

        // Assert
        Assert.Equal(major, version.Major);
        Assert.Equal(minor, version.Minor);
        Assert.Equal(patch, version.Patch);
    }

    [Theory]
    [InlineData("1.2")]
    [InlineData("v1.2.3")]
    [InlineData("1.2.3.4")]
    [InlineData("  ")]
    public void Parse_RejectsMalformedVersions(string text)
    {
        // Act and Assert
        Assert.Throws<FormatException>(() => SchemaVersion.Parse(text));
    }

    [Fact]
    public void CompareTo_OrdersVersions()
    {
        // Arrange
        var oldest = SchemaVersion.Parse("1.2.3");
        var middle = SchemaVersion.Parse("1.3.0");
        var newest = SchemaVersion.Parse("2.0.0");

        // Act and Assert
        Assert.True(oldest.CompareTo(middle) < 0);
        Assert.True(middle.CompareTo(newest) < 0);
        Assert.True(newest.CompareTo(oldest) > 0);
        Assert.Equal(0, oldest.CompareTo(SchemaVersion.Parse("1.2.3")));
    }

    [Fact]
    public void Analyze_ClassifiesAddedRemovedRetypedAndNewlyRequired()
    {
        // Arrange
        var previous = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject { ["type"] = "string" },
                ["vat"] = new JsonObject { ["type"] = "string" },
                ["score"] = new JsonObject { ["type"] = "integer" }
            },
            ["required"] = new JsonArray("name")
        };
        var next = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject { ["type"] = "string" },
                ["score"] = new JsonObject { ["type"] = "string" },
                ["notes"] = new JsonObject { ["type"] = "string" }
            },
            ["required"] = new JsonArray("name", "vat")
        };

        // Act
        var analysis = AdditiveVersioning.Analyze(previous, next);

        // Assert
        Assert.Equal(new[] { "notes" }, analysis.AddedProperties);
        Assert.Equal(new[] { "vat" }, analysis.RemovedProperties);
        Assert.Equal(new[] { "score" }, analysis.RetypedProperties);
        Assert.Equal(new[] { "vat" }, analysis.NewlyRequiredProperties);
        Assert.False(analysis.IsAdditive);
        Assert.Equal(VersionBump.Major, analysis.RequiredBump);
    }

    [Fact]
    public void Analyze_AdditiveChange_RequiresMinorBump()
    {
        // Arrange
        var previous = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject { ["type"] = "string" }
            },
            ["required"] = new JsonArray("name")
        };
        var next = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject { ["type"] = "string" },
                ["notes"] = new JsonObject { ["type"] = "string" }
            },
            ["required"] = new JsonArray("name")
        };

        // Act
        var analysis = AdditiveVersioning.Analyze(previous, next);

        // Assert
        Assert.Empty(analysis.RemovedProperties);
        Assert.Empty(analysis.RetypedProperties);
        Assert.True(analysis.IsAdditive);
        Assert.Equal(VersionBump.Minor, analysis.RequiredBump);
    }

    [Fact]
    public void ValidateBump_MajorChangeWithoutDeprecation_IsReported()
    {
        // Arrange
        var analysis = new VersioningAnalysis(
            Array.Empty<string>(),
            new[] { "vat" },
            new[] { "score" },
            Array.Empty<string>());

        // Act
        var issues = AdditiveVersioning.ValidateBump(
            SchemaVersion.Parse("1.2.0"),
            SchemaVersion.Parse("2.0.0"),
            analysis,
            Array.Empty<DeprecationRecord>());

        // Assert
        Assert.Equal(2, issues.Count);
        Assert.All(issues, issue => Assert.Contains("deprecation record", issue.Reason));
    }

    [Fact]
    public void ValidateBump_MajorChangeWithDeprecations_IsAccepted()
    {
        // Arrange
        var analysis = new VersioningAnalysis(
            Array.Empty<string>(),
            new[] { "vat" },
            new[] { "score" },
            Array.Empty<string>());
        var deprecations = new[]
        {
            new DeprecationRecord("vat", "replaced by tax-id; rows migrate by copying vat to tax_id"),
            new DeprecationRecord("score", "now a string grade; dual-read during the window")
        };

        // Act
        var issues = AdditiveVersioning.ValidateBump(
            SchemaVersion.Parse("1.2.0"),
            SchemaVersion.Parse("2.0.0"),
            analysis,
            deprecations);

        // Assert
        Assert.Empty(issues);
    }

    [Fact]
    public void ValidateBump_AdditiveChangeWithoutMinorBump_IsReported()
    {
        // Arrange
        var analysis = new VersioningAnalysis(
            new[] { "notes" },
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>());

        // Act
        var issues = AdditiveVersioning.ValidateBump(
            SchemaVersion.Parse("1.2.0"),
            SchemaVersion.Parse("1.2.1"),
            analysis,
            Array.Empty<DeprecationRecord>());

        // Assert
        var issue = Assert.Single(issues);
        Assert.Contains("minor version bump", issue.Reason);
    }

    [Fact]
    public void ValidateBump_AdditiveChangeWithMinorBump_IsAccepted()
    {
        // Arrange
        var analysis = new VersioningAnalysis(
            new[] { "notes" },
            Array.Empty<string>(),
            Array.Empty<string>(),
            new[] { "vat" });

        // Act
        var issues = AdditiveVersioning.ValidateBump(
            SchemaVersion.Parse("1.2.0"),
            SchemaVersion.Parse("1.3.0"),
            analysis,
            Array.Empty<DeprecationRecord>());

        // Assert
        Assert.Empty(issues);
    }

    [Fact]
    public void ValidateBump_NonIncreasingVersion_IsReported()
    {
        // Arrange
        var analysis = new VersioningAnalysis(
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>());

        // Act
        var issues = AdditiveVersioning.ValidateBump(
            SchemaVersion.Parse("1.2.0"),
            SchemaVersion.Parse("1.2.0"),
            analysis,
            Array.Empty<DeprecationRecord>());

        // Assert
        var issue = Assert.Single(issues);
        Assert.Contains("must be greater", issue.Reason);
    }

    [Fact]
    public void ValidateBump_AnnotationOnlyChange_UsesPatch()
    {
        // Arrange
        var analysis = new VersioningAnalysis(
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>());

        // Act
        var issues = AdditiveVersioning.ValidateBump(
            SchemaVersion.Parse("1.2.0"),
            SchemaVersion.Parse("1.2.1"),
            analysis,
            Array.Empty<DeprecationRecord>());

        // Assert
        Assert.Empty(issues);
    }
}
