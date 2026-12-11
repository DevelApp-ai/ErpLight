using System.Text.Json.Nodes;

namespace ERP.SchemaRegistry.Tests;

/// <summary>
/// Tests for the draft 2020-12 validation pipeline (TDS v3.0 sections 4.4
/// and 13.1): JSON-Pointer error paths, keyword reporting, format handling,
/// and enforcement of composed effective schemas.
/// </summary>
public sealed class SchemaValidatorTests
{
    /// <summary>A representative effective schema covering the assertion keywords ErpLight relies on.</summary>
    private static JsonObject EffectiveSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["name"] = new JsonObject
            {
                ["type"] = "string",
                ["minLength"] = 2,
                ["maxLength"] = 20
            },
            ["email"] = new JsonObject
            {
                ["type"] = "string",
                ["format"] = "email"
            },
            ["address"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["street"] = new JsonObject
                    {
                        ["type"] = "string"
                    }
                },
                ["required"] = new JsonArray("street")
            },
            ["tags"] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject
                {
                    ["type"] = "string"
                }
            },
            ["status"] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray("draft", "active", "closed")
            }
        },
        ["required"] = new JsonArray("name"),
        ["additionalProperties"] = false
    };

    [Fact]
    public void Validate_ValidDocument_ReturnsValidWithNoIssues()
    {
        // Arrange
        var document = new JsonObject
        {
            ["name"] = "alice",
            ["email"] = "alice@example.com"
        };

        // Act
        var outcome = SchemaValidator.Validate(document, EffectiveSchema());

        // Assert
        Assert.True(outcome.IsValid);
        Assert.Empty(outcome.Issues);
    }

    [Fact]
    public void Validate_MissingRequiredProperty_ReportsRequiredAtRoot()
    {
        // Arrange
        var document = new JsonObject
        {
            ["email"] = "alice@example.com"
        };

        // Act
        var outcome = SchemaValidator.Validate(document, EffectiveSchema());

        // Assert
        Assert.False(outcome.IsValid);
        var issue = outcome.Issues.Single(i => i.Keyword == "required");
        Assert.Equal("", issue.InstancePath);
        Assert.Equal("/required", issue.SchemaPath);
    }

    [Fact]
    public void Validate_WrongType_ReportsJsonPointerPaths()
    {
        // Arrange
        var document = new JsonObject
        {
            ["name"] = 5
        };

        // Act
        var outcome = SchemaValidator.Validate(document, EffectiveSchema());

        // Assert
        Assert.False(outcome.IsValid);
        var issue = outcome.Issues.Single(i => i.Keyword == "type" && i.InstancePath == "/name");
        Assert.Equal("/properties/name/type", issue.SchemaPath);
    }

    [Fact]
    public void Validate_MinLengthViolation_ReportsBoundAtProperty()
    {
        // Arrange
        var document = new JsonObject
        {
            ["name"] = "a"
        };

        // Act
        var outcome = SchemaValidator.Validate(document, EffectiveSchema());

        // Assert
        Assert.False(outcome.IsValid);
        var issue = outcome.Issues.Single(i => i.Keyword == "minLength");
        Assert.Equal("/name", issue.InstancePath);
        Assert.Equal("/properties/name/minLength", issue.SchemaPath);
    }

    [Fact]
    public void Validate_NestedPropertyTypeMismatch_ReportsNestedPointer()
    {
        // Arrange
        var document = new JsonObject
        {
            ["name"] = "alice",
            ["address"] = new JsonObject
            {
                ["street"] = 5
            }
        };

        // Act
        var outcome = SchemaValidator.Validate(document, EffectiveSchema());

        // Assert
        Assert.False(outcome.IsValid);
        var issue = outcome.Issues.Single(i => i.Keyword == "type" && i.InstancePath == "/address/street");
        Assert.Equal("/properties/address/properties/street/type", issue.SchemaPath);
    }

    [Fact]
    public void Validate_NestedMissingRequired_ReportsPointerToObject()
    {
        // Arrange
        var document = new JsonObject
        {
            ["name"] = "alice",
            ["address"] = new JsonObject()
        };

        // Act
        var outcome = SchemaValidator.Validate(document, EffectiveSchema());

        // Assert
        Assert.False(outcome.IsValid);
        var issue = outcome.Issues.Single(i => i.Keyword == "required" && i.InstancePath == "/address");
        Assert.Equal("/properties/address/required", issue.SchemaPath);
    }

    [Fact]
    public void Validate_ArrayItemTypeMismatch_ReportsIndexPointer()
    {
        // Arrange
        var document = new JsonObject
        {
            ["name"] = "alice",
            ["tags"] = new JsonArray("a", "b", 5)
        };

        // Act
        var outcome = SchemaValidator.Validate(document, EffectiveSchema());

        // Assert
        Assert.False(outcome.IsValid);
        var issue = outcome.Issues.Single(i => i.Keyword == "type" && i.InstancePath == "/tags/2");
        // The items subschema evaluation contributes its own path segment,
        // so the failing keyword appends to /properties/tags/items/items.
        Assert.Equal("/properties/tags/items/items/type", issue.SchemaPath);
    }

    [Fact]
    public void Validate_EnumViolation_ReportsEnumKeyword()
    {
        // Arrange
        var document = new JsonObject
        {
            ["name"] = "alice",
            ["status"] = "archived"
        };

        // Act
        var outcome = SchemaValidator.Validate(document, EffectiveSchema());

        // Assert
        Assert.False(outcome.IsValid);
        var issue = outcome.Issues.Single(i => i.Keyword == "enum");
        Assert.Equal("/status", issue.InstancePath);
        Assert.Equal("/properties/status/enum", issue.SchemaPath);
    }

    [Fact]
    public void Validate_UnknownProperty_ReportsAtObjectLevel()
    {
        // Arrange
        var document = new JsonObject
        {
            ["name"] = "alice",
            ["region"] = "eu"
        };

        // Act
        var outcome = SchemaValidator.Validate(document, EffectiveSchema());

        // Assert: the draft 2020-12 keyword reports the violation on the
        // containing object (the message names the offending property), so
        // the write path returns "" and the offending property is in the
        // message rather than the instance path.
        Assert.False(outcome.IsValid);
        var issue = outcome.Issues.Single(i => i.Keyword == "additionalProperties");
        Assert.Equal("", issue.InstancePath);
    }

    [Fact]
    public void Validate_FormatIsAnnotationByDefault_AndAssertedWhenRequired()
    {
        // Arrange
        var document = new JsonObject
        {
            ["name"] = "alice",
            ["email"] = "not-an-email"
        };

        // Act
        var lenient = SchemaValidator.Validate(document, EffectiveSchema());
        var strict = SchemaValidator.Validate(document, EffectiveSchema(), requireFormatValidation: true);

        // Assert
        Assert.True(lenient.IsValid);
        Assert.False(strict.IsValid);
        var issue = strict.Issues.Single(i => i.Keyword == "format");
        Assert.Equal("/email", issue.InstancePath);
    }

    [Fact]
    public void Validate_RootTypeMismatch_ReportsAtRoot()
    {
        // Arrange
        var document = JsonValue.Create("hello")!;
        var schema = new JsonObject
        {
            ["type"] = "object"
        };

        // Act
        var outcome = SchemaValidator.Validate(document, schema);

        // Assert
        Assert.False(outcome.IsValid);
        var issue = outcome.Issues.Single(i => i.Keyword == "type");
        Assert.Equal("", issue.InstancePath);
        Assert.Equal("/type", issue.SchemaPath);
    }

    [Fact]
    public void ComposeThenValidate_TightenedBoundIsEnforced()
    {
        // Arrange: a company overlay tightens maxLength from 20 to 5.
        var core = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject
                {
                    ["type"] = "string",
                    ["maxLength"] = 20
                }
            }
        };
        var overlay = new OverlayDocument(
            SchemaLayer.Company,
            "acme-strict-names",
            "1.0.0",
            new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["name"] = new JsonObject
                    {
                        ["maxLength"] = 5
                    }
                }
            });
        var effective = CompositionEngine.Compose(core, overlay);
        var compiled = SchemaValidator.Compile(effective);

        // Act
        var shortName = compiled.Validate(new JsonObject { ["name"] = "abc" });
        var longName = compiled.Validate(new JsonObject { ["name"] = "abcdefgh" });

        // Assert
        Assert.True(effective.IsValid);
        Assert.True(shortName.IsValid);
        Assert.False(longName.IsValid);
        Assert.Contains(longName.Issues, i => i.Keyword == "maxLength" && i.InstancePath == "/name");
    }

    [Fact]
    public void ComposeThenValidate_UserAddedPropertyIsEnforced()
    {
        // Arrange: a user overlay adds a vatNo field the core never had.
        var core = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject
                {
                    ["type"] = "string"
                }
            }
        };
        var overlay = new OverlayDocument(
            SchemaLayer.User,
            "fields-vat",
            "1.0.0",
            new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["vatNo"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["maxLength"] = 10
                    }
                }
            });
        var effective = CompositionEngine.Compose(core, overlay);
        var compiled = SchemaValidator.Compile(effective);

        // Act
        var withoutOptionalField = compiled.Validate(new JsonObject { ["name"] = "alice" });
        var withWrongType = compiled.Validate(new JsonObject
        {
            ["name"] = "alice",
            ["vatNo"] = 12345
        });

        // Assert
        Assert.True(effective.IsValid);
        Assert.True(withoutOptionalField.IsValid);
        Assert.False(withWrongType.IsValid);
        Assert.Contains(withWrongType.Issues, i => i.Keyword == "type" && i.InstancePath == "/vatNo");
    }

    [Fact]
    public void Compile_ConflictingComposition_ThrowsInsteadOfEnforcing()
    {
        // Arrange: a company overlay tries to relax maxLength from 5 to 30,
        // which composition refuses without a justified override.
        var core = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject
                {
                    ["type"] = "string",
                    ["maxLength"] = 5
                }
            }
        };
        var overlay = new OverlayDocument(
            SchemaLayer.Company,
            "acme-lenient-names",
            "1.0.0",
            new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["name"] = new JsonObject
                    {
                        ["maxLength"] = 30
                    }
                }
            });
        var effective = CompositionEngine.Compose(core, overlay);

        // Act + Assert
        Assert.False(effective.IsValid);
        Assert.Throws<InvalidOperationException>(() => SchemaValidator.Compile(effective));
    }

    [Fact]
    public void CompiledSchema_IsReusableAcrossEvaluations()
    {
        // Arrange
        var compiled = SchemaValidator.Compile(EffectiveSchema());

        // Act
        var first = compiled.Validate(new JsonObject { ["name"] = "alice" });
        var second = compiled.Validate(new JsonObject { ["name"] = "a" });
        var third = compiled.Validate(new JsonObject { ["name"] = "bob" });

        // Assert
        Assert.True(first.IsValid);
        Assert.False(second.IsValid);
        Assert.True(third.IsValid);
    }

    [Fact]
    public void Compile_SameSchemaTwice_UsesIndependentRegistries()
    {
        // Arrange: JsonSchema.Net's registry disallows duplicate registration,
        // so compilation must not share the global registry.
        var first = SchemaValidator.Compile(EffectiveSchema());
        var second = SchemaValidator.Compile(EffectiveSchema());

        // Act
        var outcome = second.Validate(new JsonObject { ["name"] = "alice" });

        // Assert
        Assert.True(outcome.IsValid);
        Assert.True(first.Validate(new JsonObject { ["name"] = "alice" }).IsValid);
    }

    [Fact]
    public void Validate_NullArguments_Throw()
    {
        // Arrange
        var compiled = SchemaValidator.Compile(EffectiveSchema());

        // Act + Assert
        Assert.Throws<ArgumentNullException>(() => SchemaValidator.Compile((JsonObject)null!));
        Assert.Throws<ArgumentNullException>(() => compiled.Validate(null!));
        Assert.Throws<ArgumentNullException>(
            () => SchemaValidator.Validate(new JsonObject { ["name"] = "alice" }, null!));
    }
}
