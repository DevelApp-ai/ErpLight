
using System.Text.Json.Nodes;

namespace ERP.SchemaRegistry.Tests;

/// <summary>Tests for the x-erplight annotation vocabulary (TDS v3.0 section 4.3).</summary>
public sealed class ErpAnnotationsTests
{
    [Fact]
    public void IsErpAnnotation_RecognizesVocabulary()
    {
        // Act
        var known = ErpAnnotations.IsErpAnnotation(ErpAnnotations.PersonalData);
        var unknown = ErpAnnotations.IsErpAnnotation("x-someone-else.keyword");

        // Assert
        Assert.True(known);
        Assert.False(unknown);
    }

    [Fact]
    public void ValidateAnnotationShapes_EmptyOnWellFormedSchema()
    {
        // Arrange
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["vat"] = new JsonObject
                {
                    ["type"] = "string",
                    [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "identifier" },
                    [ErpAnnotations.Audit] = new JsonObject { ["category"] = "changes" },
                    [ErpAnnotations.Ai] = new JsonObject { ["category"] = "never-exposed" },
                    [ErpAnnotations.DataOwner] = "finance-team"
                }
            }
        };

        // Act
        var issues = ErpAnnotations.ValidateAnnotationShapes(schema);

        // Assert
        Assert.Empty(issues);
    }

    [Fact]
    public void ValidateAnnotationShapes_FlagsUnknownCategory()
    {
        // Arrange
        var schema = new JsonObject
        {
            [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "secret" }
        };

        // Act
        var issues = ErpAnnotations.ValidateAnnotationShapes(schema);

        // Assert: the issue carries the offending category value, not the keyword.
        var issue = Assert.Single(issues);
        Assert.Equal("secret", issue.Value);
        Assert.Contains("category must be one of", issue.Reason);
    }

    [Fact]
    public void ValidateAnnotationShapes_FlagsNonObjectAnnotation()
    {
        // Arrange
        var schema = new JsonObject
        {
            [ErpAnnotations.PersonalData] = "identifier"
        };

        // Act
        var issues = ErpAnnotations.ValidateAnnotationShapes(schema);

        // Assert
        var issue = Assert.Single(issues);
        Assert.Contains("must be an object with a non-empty string 'category'", issue.Reason);
    }

    [Fact]
    public void ValidateAnnotationShapes_FlagsEmptyDataOwner()
    {
        // Arrange
        var schema = new JsonObject
        {
            [ErpAnnotations.DataOwner] = " "
        };

        // Act
        var issues = ErpAnnotations.ValidateAnnotationShapes(schema);

        // Assert
        var issue = Assert.Single(issues);
        Assert.Equal(ErpAnnotations.DataOwner, issue.Value);
        Assert.Contains("non-empty string naming the owning role", issue.Reason);
    }

    [Fact]
    public void ValidateAnnotationShapes_WalksNestedProperties()
    {
        // Arrange
        var schema = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["address"] = new JsonObject
                {
                    ["properties"] = new JsonObject
                    {
                        ["street"] = new JsonObject
                        {
                            [ErpAnnotations.Audit] = new JsonObject { ["category"] = "sometimes" }
                        }
                    }
                }
            }
        };

        // Act
        var issues = ErpAnnotations.ValidateAnnotationShapes(schema);

        // Assert
        var issue = Assert.Single(issues);
        Assert.Equal("properties/address/properties/street/x-erplight.audit", issue.Path);
    }

    [Fact]
    public void IsErpAnnotation_RecognizesHierarchy()
    {
        // Act
        var known = ErpAnnotations.IsErpAnnotation(ErpAnnotations.Hierarchy);

        // Assert
        Assert.True(known);
    }

    [Fact]
    public void ValidateAnnotationShapes_EmptyOnWellFormedHierarchy()
    {
        // Arrange
        var schema = new JsonObject
        {
            [ErpAnnotations.Hierarchy] = new JsonObject
            {
                ["path"] = true,
                ["maxDepth"] = 5,
                ["cycles"] = "forbidden"
            }
        };

        // Act
        var issues = ErpAnnotations.ValidateAnnotationShapes(schema);

        // Assert
        Assert.Empty(issues);
    }

    [Fact]
    public void ValidateAnnotationShapes_FlagsNonObjectHierarchy()
    {
        // Arrange
        var schema = new JsonObject
        {
            [ErpAnnotations.Hierarchy] = "adjacency"
        };

        // Act
        var issues = ErpAnnotations.ValidateAnnotationShapes(schema);

        // Assert
        var issue = Assert.Single(issues);
        Assert.Contains("must be an object with optional path, maxDepth and cycles members", issue.Reason);
    }

    [Fact]
    public void ValidateAnnotationShapes_FlagsBadMaxDepth()
    {
        // Arrange
        var schema = new JsonObject
        {
            [ErpAnnotations.Hierarchy] = new JsonObject { ["maxDepth"] = 0 }
        };

        // Act
        var issues = ErpAnnotations.ValidateAnnotationShapes(schema);

        // Assert
        var issue = Assert.Single(issues);
        Assert.Equal("x-erplight.hierarchy/maxDepth", issue.Path);
        Assert.Contains("'maxDepth' must be a positive integer", issue.Reason);
    }

    [Fact]
    public void ValidateAnnotationShapes_FlagsBadCyclesPolicy()
    {
        // Arrange
        var schema = new JsonObject
        {
            [ErpAnnotations.Hierarchy] = new JsonObject { ["cycles"] = "allowed" }
        };

        // Act
        var issues = ErpAnnotations.ValidateAnnotationShapes(schema);

        // Assert
        var issue = Assert.Single(issues);
        Assert.Equal("x-erplight.hierarchy/cycles", issue.Path);
        Assert.Contains("'cycles' must be \"forbidden\"", issue.Reason);
    }

    [Fact]
    public void ValidateAnnotationShapes_FlagsNonBooleanPath()
    {
        // Arrange
        var schema = new JsonObject
        {
            [ErpAnnotations.Hierarchy] = new JsonObject { ["path"] = "yes" }
        };

        // Act
        var issues = ErpAnnotations.ValidateAnnotationShapes(schema);

        // Assert
        var issue = Assert.Single(issues);
        Assert.Equal("x-erplight.hierarchy/path", issue.Path);
        Assert.Contains("'path' must be a boolean", issue.Reason);
    }
}
