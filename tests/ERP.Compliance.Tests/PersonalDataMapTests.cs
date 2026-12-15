using Xunit;
using System.Text.Json.Nodes;
using ERP.SchemaRegistry;

namespace ERP.Compliance.Tests;

public sealed class PersonalDataMapTests
{
    [Fact]
    public void Build_CollectsAnnotatedField_WithCategoryOwnerAndRetention()
    {
        // Arrange
        var schema = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["email"] = new JsonObject
                {
                    ["type"] = "string",
                    [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "contact" },
                    [ErpAnnotations.DataOwner] = "privacy-team",
                    [ErpAnnotations.Retention] = "contact-default"
                }
            }
        };

        // Act
        var entries = PersonalDataMapBuilder.Build("party", "person", schema);

        // Assert
        var entry = Assert.Single(entries);
        Assert.Equal("party", entry.Module);
        Assert.Equal("person", entry.Entity);
        Assert.Equal("email", entry.Path);
        Assert.Equal("contact", entry.Category);
        Assert.Equal("privacy-team", entry.DataOwner);
        Assert.Equal("contact-default", entry.RetentionClass);
    }

    [Fact]
    public void Build_IgnoresFieldsWithoutPersonalDataAnnotation()
    {
        // Arrange
        var schema = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject
                {
                    ["type"] = "string",
                    [ErpAnnotations.DataOwner] = "sales-team"
                }
            }
        };

        // Act
        var entries = PersonalDataMapBuilder.Build("party", "person", schema);

        // Assert
        Assert.Empty(entries);
    }

    [Fact]
    public void Build_LeavesOwnerAndRetentionNull_WhenNotAnnotated()
    {
        // Arrange
        var schema = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["email"] = new JsonObject
                {
                    ["type"] = "string",
                    [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "contact" }
                }
            }
        };

        // Act
        var entries = PersonalDataMapBuilder.Build("party", "person", schema);

        // Assert
        var entry = Assert.Single(entries);
        Assert.Null(entry.DataOwner);
        Assert.Null(entry.RetentionClass);
    }

    [Fact]
    public void Build_WalksNestedObjectProperties_WithSlashedPaths()
    {
        // Arrange
        var schema = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["homeAddress"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["street"] = new JsonObject
                        {
                            ["type"] = "string",
                            [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "contact" }
                        }
                    }
                }
            }
        };

        // Act
        var entries = PersonalDataMapBuilder.Build("party", "person", schema);

        // Assert
        var entry = Assert.Single(entries);
        Assert.Equal("homeAddress/street", entry.Path);
        Assert.Equal("contact", entry.Category);
    }

    [Fact]
    public void Build_WalksArrayItemProperties_SharingTheArrayPath()
    {
        // Arrange
        var schema = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["phones"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["number"] = new JsonObject
                            {
                                ["type"] = "string",
                                [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "identifier" }
                            }
                        }
                    }
                }
            }
        };

        // Act
        var entries = PersonalDataMapBuilder.Build("party", "person", schema);

        // Assert
        var entry = Assert.Single(entries);
        Assert.Equal("phones/number", entry.Path);
        Assert.Equal("identifier", entry.Category);
    }

    [Fact]
    public void Build_OrdersEntriesByPath()
    {
        // Arrange
        var schema = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["zebra"] = new JsonObject { [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "identifier" } },
                ["alpha"] = new JsonObject { [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "identifier" } },
                ["middle"] = new JsonObject { [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "identifier" } }
            }
        };

        // Act
        var entries = PersonalDataMapBuilder.Build("party", "person", schema);

        // Assert
        Assert.Equal(new[] { "alpha", "middle", "zebra" }, entries.Select(e => e.Path).ToArray());
    }

    [Fact]
    public void Build_ThrowsOnMalformedPersonalDataAnnotation()
    {
        // Arrange
        var schema = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["email"] = new JsonObject
                {
                    ["type"] = "string",
                    [ErpAnnotations.PersonalData] = "contact"
                }
            }
        };

        // Act + Assert
        var ex = Assert.Throws<ArgumentException>(() => PersonalDataMapBuilder.Build("party", "person", schema));
        Assert.Contains("email", ex.Message);
    }

    [Fact]
    public void Build_ThrowsOnUnknownCategory()
    {
        // Arrange
        var schema = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["email"] = new JsonObject
                {
                    ["type"] = "string",
                    [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "very-personal" }
                }
            }
        };

        // Act + Assert
        Assert.Throws<ArgumentException>(() => PersonalDataMapBuilder.Build("party", "person", schema));
    }

    [Fact]
    public void Build_ThrowsOnBlankRetentionAnnotation()
    {
        // Arrange
        var schema = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["email"] = new JsonObject
                {
                    ["type"] = "string",
                    [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "contact" },
                    [ErpAnnotations.Retention] = " "
                }
            }
        };

        // Act + Assert
        Assert.Throws<ArgumentException>(() => PersonalDataMapBuilder.Build("party", "person", schema));
    }

    [Fact]
    public void Build_AcceptsRetentionClassObjectForm()
    {
        // Arrange
        var schema = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["email"] = new JsonObject
                {
                    ["type"] = "string",
                    [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "contact" },
                    [ErpAnnotations.Retention] = new JsonObject { ["class"] = "contact-default" }
                }
            }
        };

        // Act
        var entries = PersonalDataMapBuilder.Build("party", "person", schema);

        // Assert
        var entry = Assert.Single(entries);
        Assert.Equal("contact-default", entry.RetentionClass);
    }

    [Fact]
    public void Build_ThrowsOnBlankModule()
    {
        // Arrange
        var schema = new JsonObject { ["properties"] = new JsonObject() };

        // Act + Assert
        Assert.Throws<ArgumentException>(() => PersonalDataMapBuilder.Build(" ", "person", schema));
    }

    [Fact]
    public void ByEntity_GroupsAndOrdersEntriesPerEntity()
    {
        // Arrange
        var entries = new List<PersonalDataEntry>
        {
            new("orders", "invoice", "buyerEmail", "identifier", null, null),
            new("party", "person", "email", "contact", null, null),
            new("party", "person", "name", "identifier", null, null),
            new("party", "company", "cvr", "identifier", null, null)
        };
        var document = new DataMapDocument(null, DateTimeOffset.UtcNow, entries);

        // Act
        var groups = document.ByEntity().Select(g => (g.Key.Module, g.Key.Entity, g.Count())).ToList();

        // Assert
        Assert.Equal(3, groups.Count);
        Assert.Equal(("orders", "invoice", 1), groups[0]);
        Assert.Equal(("party", "company", 1), groups[1]);
        Assert.Equal(("party", "person", 2), groups[2]);
    }
}
