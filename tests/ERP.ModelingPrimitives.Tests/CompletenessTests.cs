using System.Text.Json.Nodes;

namespace ERP.ModelingPrimitives.Tests;

/// <summary>Tests for the record state and completeness evaluation (TDS v3.0 section 6.5).</summary>
public sealed class CompletenessTests
{
    private static JsonObject OrderSchema()
    {
        return new JsonObject
        {
            ["type"] = "object",
            ["required"] = new JsonArray("orderNo", "carrier", "party"),
            ["properties"] = new JsonObject
            {
                ["orderNo"] = new JsonObject { ["type"] = "string" },
                ["carrier"] = new JsonObject { ["type"] = "string" },
                ["party"] = new JsonObject
                {
                    ["type"] = "object",
                    ["required"] = new JsonArray("name", "email"),
                    ["properties"] = new JsonObject
                    {
                        ["name"] = new JsonObject { ["type"] = "string" },
                        ["email"] = new JsonObject { ["type"] = "string" }
                    }
                }
            }
        };
    }

    [Fact]
    public void Evaluate_CompleteWhenRequiredPresent()
    {
        // Arrange
        var instance = new JsonObject
        {
            ["orderNo"] = "SO-1",
            ["carrier"] = "DHL",
            ["party"] = new JsonObject { ["name"] = "Acme", ["email"] = "acme@example.org" }
        };

        // Act
        var result = Completeness.Evaluate(OrderSchema(), instance);

        // Assert
        Assert.True(result.IsComplete);
        Assert.Empty(result.MissingPaths);
    }

    [Fact]
    public void Evaluate_ReportsMissingRequiredWithPointer()
    {
        // Arrange: orderNo and carrier are missing.
        var instance = new JsonObject
        {
            ["party"] = new JsonObject { ["name"] = "Acme", ["email"] = "acme@example.org" }
        };

        // Act
        var result = Completeness.Evaluate(OrderSchema(), instance);

        // Assert: schema order, JSON-Pointer-style paths.
        Assert.False(result.IsComplete);
        Assert.Equal(new[] { "orderNo", "carrier" }, result.MissingPaths);
    }

    [Fact]
    public void Evaluate_BlankStringIsMissing()
    {
        // Arrange
        var instance = new JsonObject
        {
            ["orderNo"] = "SO-1",
            ["carrier"] = "   ",
            ["party"] = new JsonObject { ["name"] = "Acme", ["email"] = "acme@example.org" }
        };

        // Act
        var result = Completeness.Evaluate(OrderSchema(), instance);

        // Assert
        Assert.Equal(new[] { "carrier" }, result.MissingPaths);
    }

    [Fact]
    public void Evaluate_WalksPresentNestedObjects()
    {
        // Arrange: the party object is present but missing its email.
        var instance = new JsonObject
        {
            ["orderNo"] = "SO-1",
            ["carrier"] = "DHL",
            ["party"] = new JsonObject { ["name"] = "Acme" }
        };

        // Act
        var result = Completeness.Evaluate(OrderSchema(), instance);

        // Assert: the nested required member carries its nested pointer.
        Assert.False(result.IsComplete);
        Assert.Equal(new[] { "party/email" }, result.MissingPaths);
    }

    [Fact]
    public void Evaluate_ReportsAbsentObjectOnceWithoutRecursing()
    {
        // Arrange: the whole party object is absent.
        var instance = new JsonObject { ["orderNo"] = "SO-1", ["carrier"] = "DHL" };

        // Act
        var result = Completeness.Evaluate(OrderSchema(), instance);

        // Assert: only the party pointer, no speculative nested pointers.
        Assert.Equal(new[] { "party" }, result.MissingPaths);
    }

    [Fact]
    public void Evaluate_NoRequiredMembersIsComplete()
    {
        // Arrange
        var schema = new JsonObject { ["type"] = "object" };
        var instance = new JsonObject();

        // Act
        var result = Completeness.Evaluate(schema, instance);

        // Assert
        Assert.True(result.IsComplete);
        Assert.Empty(result.MissingPaths);
    }
}
