using System.Text.Json.Nodes;

namespace ERP.SchemaRegistry.Tests;

/// <summary>
/// Tests for the most-restrictive-wins composition engine (TDS v3.0 sections
/// 4.3 and 12): additive growth, tightening, refusal, and justified overrides.
/// </summary>
public sealed class CompositionEngineTests
{
    private static JsonObject CoreSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["name"] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = 20,
                ["description"] = "Customer name"
            },
            ["region"] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray("dk", "se")
            },
            ["score"] = new JsonObject
            {
                ["type"] = new JsonArray("string", "integer")
            },
            ["address"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["street"] = new JsonObject { ["type"] = "string" }
                },
                ["required"] = new JsonArray("street")
            }
        },
        ["required"] = new JsonArray("name")
    };

    private static OverlayDocument IndustryOverlay(JsonObject schema) =>
        new(SchemaLayer.Industry, "construction", "1.0.0", schema);

    private static OverlayDocument CompanyOverlay(JsonObject schema) =>
        new(SchemaLayer.Company, "eu-crm", "1.2.0", schema);

    private static JsonObject Property(EffectiveSchema effective, string name) =>
        (JsonObject)((JsonObject)effective.Schema["properties"]!)[name]!;

    [Fact]
    public void Compose_AllOfEntries_AreAppended()
    {
        // Arrange
        var overlay = IndustryOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject
                {
                    ["allOf"] = new JsonArray(new JsonObject { ["minLength"] = 2 })
                }
            }
        });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.True(effective.IsValid);
        var allOf = (JsonArray)Property(effective, "name")["allOf"]!;
        var entry = (JsonObject)allOf[0]!;
        Assert.Equal(2, entry["minLength"]!.GetValue<int>());

        var attribution = effective.Attribution.Single(p => p.PropertyName == "name");
        Assert.Contains(attribution.Contributions, c => c.Keyword == "allOf");
    }

    [Fact]
    public void Compose_ForbiddenProperty_NeedsOverrideToChange()
    {
        // Arrange: the core forbids internalNote; the overlay tries to enable it.
        var core = CoreSchema();
        ((JsonObject)core["properties"]!)["internalNote"] = false;
        var overlay = IndustryOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["internalNote"] = new JsonObject { ["type"] = "string" }
            }
        });

        // Act
        var refused = CompositionEngine.Compose(core, overlay);

        // Assert
        Assert.False(refused.IsValid);
        var conflict = Assert.Single(refused.Conflicts);
        Assert.Equal("internalNote", conflict.PropertyName);
        Assert.Equal("false", conflict.Keyword);
        Assert.Contains("forbidden by a lower layer", conflict.Reason);

        // Arrange again: the same overlay, now with the waiver.
        var waived = new OverlayDocument(
            SchemaLayer.Industry,
            "construction",
            "1.0.0",
            new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["internalNote"] = new JsonObject { ["type"] = "string" }
                }
            },
            new[]
            {
                new JustifiedOverride(
                    "properties/internalNote",
                    "Industry module needs its own internal note field",
                    "larsbuch")
            });

        // Act
        var effective = CompositionEngine.Compose(core, waived);

        // Assert
        Assert.True(effective.IsValid);
        Assert.Equal("string", Property(effective, "internalNote")["type"]!.GetValue<string>());
        var applied = Assert.Single(effective.AppliedOverrides);
        Assert.Equal("properties/internalNote", applied.TargetPath);
    }

    [Fact]
    public void Compose_WithoutOverlays_ReturnsCoreAttributedToCoreLayer()
    {
        // Act
        var effective = CompositionEngine.Compose(CoreSchema());

        // Assert
        Assert.True(effective.IsValid);
        Assert.Empty(effective.Conflicts);
        Assert.All(effective.Attribution, property =>
            Assert.Equal(SchemaLayer.Core, property.DeclaredBy));
        Assert.Equal(4, effective.Attribution.Count);
    }

    [Fact]
    public void Compose_AdditiveProperty_IsDeclaredByTheOverlay()
    {
        // Arrange
        var overlay = IndustryOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["certificateNo"] = new JsonObject
                {
                    ["type"] = "string",
                    ["pattern"] = "^CERT-"
                }
            }
        });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.True(effective.IsValid);
        var certificateNo = Property(effective, "certificateNo");
        Assert.Equal("string", certificateNo["type"]!.GetValue<string>());

        var attribution = effective.Attribution.Single(p => p.PropertyName == "certificateNo");
        Assert.Equal(SchemaLayer.Industry, attribution.DeclaredBy);
        Assert.Contains(attribution.Contributions, c => c.Keyword == "type");
        Assert.Contains(attribution.Contributions, c => c.Keyword == "pattern");
    }

    [Fact]
    public void Compose_TypeIntersection_TightensToTheIntersection()
    {
        // Arrange: score allows string and integer; the overlay restricts to string.
        var overlay = IndustryOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["score"] = new JsonObject { ["type"] = "string" }
            }
        });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.True(effective.IsValid);
        Assert.Equal("string", Property(effective, "score")["type"]!.GetValue<string>());
        var attribution = effective.Attribution.Single(p => p.PropertyName == "score");
        Assert.Contains(attribution.Contributions, c => c.Keyword == "type");
    }

    [Fact]
    public void Compose_DisjointTypeSets_IsAConflict()
    {
        // Arrange: name is a string; the overlay tries to retype it to integer.
        var overlay = IndustryOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject { ["type"] = "integer" }
            }
        });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.False(effective.IsValid);
        var conflict = Assert.Single(effective.Conflicts);
        Assert.Equal("name", conflict.PropertyName);
        Assert.Equal("type", conflict.Keyword);
        Assert.Contains("properties/name/type", conflict.Reason);
        Assert.Equal("string", Property(effective, "name")["type"]!.GetValue<string>());
    }

    [Fact]
    public void Compose_EnumIntersection_TightensToSharedValues()
    {
        // Arrange
        var overlay = IndustryOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["region"] = new JsonObject { ["enum"] = new JsonArray("se", "no") }
            }
        });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.True(effective.IsValid);
        var merged = (JsonArray)Property(effective, "region")["enum"]!;
        var value = (JsonValue)Assert.Single(merged)!;
        Assert.Equal("se", value.GetValue<string>());
    }

    [Fact]
    public void Compose_DisjointEnums_IsAConflict()
    {
        // Arrange
        var overlay = IndustryOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["region"] = new JsonObject { ["enum"] = new JsonArray("de") }
            }
        });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.False(effective.IsValid);
        var conflict = Assert.Single(effective.Conflicts);
        Assert.Equal("region", conflict.PropertyName);
        Assert.Equal("enum", conflict.Keyword);
    }

    [Fact]
    public void Compose_TighterBound_Wins()
    {
        // Arrange
        var overlay = IndustryOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject { ["maxLength"] = 12 }
            }
        });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.True(effective.IsValid);
        Assert.Equal(12, Property(effective, "name")["maxLength"]!.GetValue<int>());
    }

    [Fact]
    public void Compose_RelaxedBound_IsAConflict()
    {
        // Arrange: the company overlay tries to raise the core's 20-character cap.
        var overlay = CompanyOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject { ["maxLength"] = 30 }
            }
        });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.False(effective.IsValid);
        var conflict = Assert.Single(effective.Conflicts);
        Assert.Equal("name", conflict.PropertyName);
        Assert.Equal("maxLength", conflict.Keyword);
        Assert.Contains("relax", conflict.Reason);
        Assert.Equal(20, Property(effective, "name")["maxLength"]!.GetValue<int>());
    }

    [Fact]
    public void Compose_RelaxedBoundWithJustifiedOverride_WinsAndIsAudited()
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
            },
            new[]
            {
                new JustifiedOverride(
                    "properties/name/maxLength",
                    "DK brick-and-mortar customers need 30 characters for their registered name",
                    "larsbuch")
            });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.True(effective.IsValid);
        Assert.Equal(30, Property(effective, "name")["maxLength"]!.GetValue<int>());
        var applied = Assert.Single(effective.AppliedOverrides);
        Assert.Equal("properties/name/maxLength", applied.TargetPath);
        Assert.Equal("eu-crm", applied.OverlayName);
        Assert.Equal("larsbuch", applied.Author);
        Assert.Contains("30 characters", applied.Justification);
    }

    [Fact]
    public void Compose_Patterns_StackInAllOf()
    {
        // Arrange
        var overlay = IndustryOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject { ["pattern"] = "^[A-Z]" }
            }
        });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.True(effective.IsValid);
        var name = Property(effective, "name");
        Assert.Null(name["pattern"]);
        var allOf = (JsonArray)name["allOf"]!;
        var entry = Assert.Single(allOf);
        Assert.Equal("^[A-Z]", ((JsonObject)entry!)["pattern"]!.GetValue<string>());
    }

    [Fact]
    public void Compose_Required_UnionAddsAndAttributes()
    {
        // Arrange
        var overlay = IndustryOverlay(new JsonObject
        {
            ["required"] = new JsonArray("region")
        });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.True(effective.IsValid);
        var required = (JsonArray)effective.Schema["required"]!;
        Assert.Equal(2, required.Count);
        Assert.Contains(required, item => item!.GetValue<string>() == "region");

        var attribution = effective.Attribution.Single(p => p.PropertyName == "region");
        Assert.Contains(attribution.Contributions, c => c.Keyword == "required");

        var entity = Assert.Single(effective.EntityContributions);
        Assert.Equal("required", entity.Keyword);
        Assert.Equal("construction", entity.OverlayName);
    }

    [Fact]
    public void Compose_AdditionalPropertiesFalse_Wins()
    {
        // Arrange
        var overlay = IndustryOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject { ["additionalProperties"] = false }
            },
            ["additionalProperties"] = false
        });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.True(effective.IsValid);
        Assert.False(Property(effective, "name")["additionalProperties"]!.GetValue<bool>());
        Assert.False(effective.Schema["additionalProperties"]!.GetValue<bool>());
        Assert.Contains(effective.EntityContributions, c => c.Keyword == "additionalProperties");
    }

    [Fact]
    public void Compose_Annotation_HigherLayerReplaces()
    {
        // Arrange
        var industry = IndustryOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject { ["description"] = "Kundenavn" }
            }
        });
        var company = CompanyOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject
                {
                    ["description"] = "Registered company name",
                    [ErpAnnotations.Ui] = new JsonObject { ["widget"] = "text" }
                }
            }
        });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), industry, company);

        // Assert
        Assert.True(effective.IsValid);
        Assert.Equal(
            "Registered company name",
            Property(effective, "name")["description"]!.GetValue<string>());
        Assert.NotNull(Property(effective, "name")[ErpAnnotations.Ui]);
    }

    [Fact]
    public void Compose_RemovalWithoutOverride_IsAConflict()
    {
        // Arrange: the company overlay tries to drop the core's name property.
        var overlay = CompanyOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["name"] = false
            }
        });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.False(effective.IsValid);
        var conflict = Assert.Single(effective.Conflicts);
        Assert.Equal("name", conflict.PropertyName);
        Assert.Equal("false", conflict.Keyword);
        Assert.Contains("removal needs a justified override", conflict.Reason);
        Assert.True(((JsonObject)effective.Schema["properties"]!).ContainsKey("name"));
    }

    [Fact]
    public void Compose_RemovalWithJustifiedOverride_RemovesAndIsAudited()
    {
        // Arrange
        var overlay = new OverlayDocument(
            SchemaLayer.User,
            "personal-view",
            "0.1.0",
            new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["score"] = false
                }
            },
            new[]
            {
                new JustifiedOverride("properties/score", "This user view never shows scores", "larsbuch")
            });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.True(effective.IsValid);
        Assert.False(((JsonObject)effective.Schema["properties"]!).ContainsKey("score"));
        Assert.DoesNotContain(effective.Attribution, p => p.PropertyName == "score");
        var applied = Assert.Single(effective.AppliedOverrides);
        Assert.Equal("properties/score", applied.TargetPath);
    }

    [Fact]
    public void Compose_NestedProperties_AddAndTighten()
    {
        // Arrange
        var overlay = IndustryOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["address"] = new JsonObject
                {
                    ["properties"] = new JsonObject
                    {
                        ["street"] = new JsonObject { ["maxLength"] = 40 },
                        ["city"] = new JsonObject { ["type"] = "string" }
                    },
                    ["required"] = new JsonArray("city")
                }
            }
        });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.True(effective.IsValid);
        var address = Property(effective, "address");
        var nested = (JsonObject)address["properties"]!;
        Assert.Equal(40, ((JsonObject)nested["street"]!)["maxLength"]!.GetValue<int>());
        Assert.Equal("string", ((JsonObject)nested["city"]!)["type"]!.GetValue<string>());
        var nestedRequired = (JsonArray)address["required"]!;
        Assert.Equal(2, nestedRequired.Count);
        Assert.Contains(nestedRequired, item => item!.GetValue<string>() == "city");

        var attribution = effective.Attribution.Single(p => p.PropertyName == "address");
        Assert.Contains(attribution.Contributions, c => c.Keyword == "properties");
        Assert.Contains(attribution.Contributions, c => c.Keyword == "properties/street/maxLength");
    }

    [Fact]
    public void Compose_NestedTypeConflict_ReportsTheNestedPointer()
    {
        // Arrange
        var overlay = IndustryOverlay(new JsonObject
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

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        var conflict = Assert.Single(effective.Conflicts);
        Assert.Equal("address", conflict.PropertyName);
        Assert.Equal("properties/street/type", conflict.Keyword);
        Assert.Contains("properties/address/properties/street/type", conflict.Reason);
    }

    [Fact]
    public void Compose_NestedRemovalWithOverride_RemovesNestedProperty()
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
                    ["address"] = new JsonObject
                    {
                        ["properties"] = new JsonObject
                        {
                            ["street"] = false
                        }
                    }
                }
            },
            new[]
            {
                new JustifiedOverride(
                    "properties/address/properties/street",
                    "EU companies use a single address line",
                    "larsbuch")
            });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), overlay);

        // Assert
        Assert.True(effective.IsValid);
        var address = Property(effective, "address");
        Assert.False(((JsonObject)address["properties"]!).ContainsKey("street"));
        var required = (JsonArray?)address["required"];
        Assert.DoesNotContain(required!, item => item!.GetValue<string>() == "street");
        var applied = Assert.Single(effective.AppliedOverrides);
        Assert.Equal("properties/address/properties/street", applied.TargetPath);
    }

    [Fact]
    public void Compose_ArrayItems_MergeRecursively()
    {
        // Arrange
        var core = CoreSchema();
        ((JsonObject)core["properties"]!)["tags"] = new JsonObject
        {
            ["type"] = "array",
            ["items"] = new JsonObject { ["type"] = "string" }
        };
        var overlay = IndustryOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["tags"] = new JsonObject
                {
                    ["items"] = new JsonObject { ["maxLength"] = 5 }
                }
            }
        });

        // Act
        var effective = CompositionEngine.Compose(core, overlay);

        // Assert
        Assert.True(effective.IsValid);
        var tags = Property(effective, "tags");
        Assert.Equal("array", tags["type"]!.GetValue<string>());
        Assert.Equal(5, ((JsonObject)tags["items"]!)["maxLength"]!.GetValue<int>());
    }

    [Fact]
    public void Compose_UnhandledKeywordCollision_IsAConflict()
    {
        // Arrange: const collides and the rules cannot combine different constants.
        var overlay = IndustryOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["region"] = new JsonObject { ["const"] = "dk" }
            }
        });
        var core = CoreSchema();
        ((JsonObject)((JsonObject)core["properties"]!)["region"]!)["const"] = "se";

        // Act
        var effective = CompositionEngine.Compose(core, overlay);

        // Assert
        Assert.False(effective.IsValid);
        var conflict = Assert.Single(effective.Conflicts);
        Assert.Equal("region", conflict.PropertyName);
        Assert.Equal("const", conflict.Keyword);
        Assert.Contains("do not combine", conflict.Reason);
    }

    [Fact]
    public void Compose_OutOfOrderOverlays_AreRejected()
    {
        // Arrange
        var userOverlay = new OverlayDocument(
            SchemaLayer.User, "personal-view", "0.1.0", new JsonObject());
        var industryOverlay = new OverlayDocument(
            SchemaLayer.Industry, "construction", "1.0.0", new JsonObject());

        // Act and Assert
        Assert.Throws<ArgumentException>(() =>
            CompositionEngine.Compose(CoreSchema(), userOverlay, industryOverlay));
    }

    [Fact]
    public void Compose_CoreLayerOverlay_IsRejected()
    {
        // Arrange
        var coreOverlay = new OverlayDocument(
            SchemaLayer.Core, "smuggled-core", "1.0.0", new JsonObject());

        // Act and Assert
        Assert.Throws<ArgumentException>(() => CompositionEngine.Compose(CoreSchema(), coreOverlay));
    }

    [Fact]
    public void Compose_SameLayerOverlays_AreAllowed()
    {
        // Arrange: two industry modules both add to the entity.
        var first = new OverlayDocument(
            SchemaLayer.Industry, "construction", "1.0.0", new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["certificateNo"] = new JsonObject { ["type"] = "string" }
                }
            });
        var second = new OverlayDocument(
            SchemaLayer.Industry, "logistics", "2.0.0", new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["docketNo"] = new JsonObject { ["type"] = "string" }
                }
            });

        // Act
        var effective = CompositionEngine.Compose(CoreSchema(), first, second);

        // Assert
        Assert.True(effective.IsValid);
        Assert.True(((JsonObject)effective.Schema["properties"]!).ContainsKey("certificateNo"));
        Assert.True(((JsonObject)effective.Schema["properties"]!).ContainsKey("docketNo"));
    }

    [Fact]
    public void Compose_DoesNotMutateCoreOrOverlays()
    {
        // Arrange
        var core = CoreSchema();
        var overlaySchema = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject { ["maxLength"] = 30 }
            }
        };
        var overlay = CompanyOverlay(overlaySchema);

        // Act
        var effective = CompositionEngine.Compose(core, overlay);

        // Assert
        Assert.False(effective.IsValid);
        var coreName = (JsonObject)((JsonObject)core["properties"]!)["name"]!;
        Assert.Equal(20, coreName["maxLength"]!.GetValue<int>());
        var overlayName = (JsonObject)((JsonObject)overlay.Schema["properties"]!)["name"]!;
        Assert.Equal(30, overlayName["maxLength"]!.GetValue<int>());
    }

    [Fact]
    public void Compose_TrueSchemaProperty_IsTightenedByOverlay()
    {
        // Arrange
        var core = CoreSchema();
        ((JsonObject)core["properties"]!)["freeText"] = true;
        var overlay = IndustryOverlay(new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["freeText"] = new JsonObject { ["type"] = "string" }
            }
        });

        // Act
        var effective = CompositionEngine.Compose(core, overlay);

        // Assert
        Assert.True(effective.IsValid);
        Assert.Equal("string", Property(effective, "freeText")["type"]!.GetValue<string>());
    }

    [Fact]
    public void Compose_EntityLevelAnnotation_ReplacesAtHigherLayer()
    {
        // Arrange
        var core = CoreSchema();
        core["description"] = "Core customer";
        var overlay = CompanyOverlay(new JsonObject
        {
            ["description"] = "Company-flavored customer"
        });

        // Act
        var effective = CompositionEngine.Compose(core, overlay);

        // Assert
        Assert.True(effective.IsValid);
        Assert.Equal(
            "Company-flavored customer",
            effective.Schema["description"]!.GetValue<string>());
        Assert.Contains(effective.EntityContributions, c => c.Keyword == "description");
    }
}
