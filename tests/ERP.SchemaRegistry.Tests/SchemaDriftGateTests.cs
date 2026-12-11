using System.Text.Json.Nodes;

namespace ERP.SchemaRegistry.Tests;

/// <summary>
/// Guard tests for the CI drift gate (TDS v3.0 section 11, milestone M15):
/// every hard invariant the TDS names for schema documents fails the gate
/// when violated and passes a clean document set: annotation shapes and
/// presence, no unregistered $ref, cycle-free $ref graph, and additive-only
/// evolution with deprecation records for incompatible bumps.
/// </summary>
public sealed class SchemaDriftGateTests
{
    private static JsonObject CoreDocument(string version = "1.0.0") => new()
    {
        ["$id"] = $"https://erplight.develapp.ai/schemas/Products/Product/{version}",
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["name"] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = 20,
                [ErpAnnotations.DataOwner] = "product-team",
            },
            ["email"] = new JsonObject
            {
                ["type"] = "string",
                ["format"] = "email",
                [ErpAnnotations.DataOwner] = "product-team",
                [ErpAnnotations.PersonalData] = new JsonObject { ["category"] = "contact" },
                [ErpAnnotations.Audit] = new JsonObject { ["category"] = "changes" },
            },
        },
        ["required"] = new JsonArray("name"),
    };

    private static RegisteredSchema Core(string version = "1.0.0", JsonObject? schema = null)
        => new("Products", "Product", SchemaLayer.Core, version, schema ?? CoreDocument(version));

    [Fact]
    public void Check_CleanDocumentSet_IsDriftFree()
    {
        // Arrange
        var schemas = new[] { Core() };

        // Act
        var findings = SchemaDriftGate.Check(schemas);

        // Assert
        Assert.Empty(findings);
    }

    [Fact]
    public void Check_MissingPersonalDataAnnotation_IsFlagged()
    {
        // Arrange: the curated list knows "phone", the schema does not annotate it.
        var schema = CoreDocument();
        schema["properties"]!["phone"] = new JsonObject
        {
            ["type"] = "string",
            [ErpAnnotations.DataOwner] = "product-team",
        };

        // Act
        var findings = SchemaDriftGate.Check(new[] { Core(schema: schema) });

        // Assert
        var finding = Assert.Single(findings);
        Assert.Equal("missing-personal-data-annotation", finding.Code);
        Assert.Equal("properties/phone", finding.TargetPath);
        Assert.Contains(ErpAnnotations.PersonalData, finding.Message);
    }

    [Fact]
    public void Check_MissingDataOwnerOnCoreField_IsFlagged()
    {
        // Arrange: L0/L1 fields must carry a data owner.
        var schema = CoreDocument();
        ((JsonObject)schema["properties"]!["name"]!).Remove(ErpAnnotations.DataOwner);

        // Act
        var findings = SchemaDriftGate.Check(new[] { Core(schema: schema) });

        // Assert
        var finding = Assert.Single(findings);
        Assert.Equal("missing-data-owner", finding.Code);
        Assert.Equal("properties/name", finding.TargetPath);
    }

    [Fact]
    public void Check_CompanyLayerField_DoesNotRequireDataOwner()
    {
        // Arrange: the owner rule is an L0/L1 rule; L2 overlays are code-free.
        var overlay = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["campaignCode"] = new JsonObject { ["type"] = "string" },
            },
        };

        // Act
        var findings = SchemaDriftGate.Check(new[]
        {
            Core(),
            new RegisteredSchema("Products", "Product", SchemaLayer.Company, "1.0.0", overlay),
        });

        // Assert
        Assert.Empty(findings);
    }

    [Fact]
    public void Check_MalformedAnnotation_IsFlagged()
    {
        // Arrange: an unknown personal-data category violates the vocabulary.
        var schema = CoreDocument();
        schema["properties"]!["email"]![ErpAnnotations.PersonalData] =
            new JsonObject { ["category"] = "secret" };

        // Act
        var findings = SchemaDriftGate.Check(new[] { Core(schema: schema) });

        // Assert
        var finding = Assert.Single(findings);
        Assert.Equal("malformed-annotation", finding.Code);
        Assert.Equal("Products.Product Core 1.0.0", finding.Document);
    }

    [Fact]
    public void Check_UnregisteredRef_IsFlagged()
    {
        // Arrange: the address subschema refs an id nothing registered.
        var schema = CoreDocument();
        schema["properties"]!["address"] = new JsonObject
        {
            ["$ref"] = "https://erplight.develapp.ai/schemas/Unknown/Address/1.0.0",
            [ErpAnnotations.DataOwner] = "product-team",
        };

        // Act
        var findings = SchemaDriftGate.Check(new[] { Core(schema: schema) });

        // Assert
        var finding = Assert.Single(findings);
        Assert.Equal("unregistered-ref", finding.Code);
        Assert.Equal("properties/address/$ref", finding.TargetPath);
    }

    [Fact]
    public void Check_RegisteredRef_IsAllowed()
    {
        // Arrange: the address document is registered, so the ref resolves.
        var address = new JsonObject
        {
            ["$id"] = "https://erplight.develapp.ai/schemas/Products/Address/1.0.0",
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["street"] = new JsonObject
                {
                    ["type"] = "string",
                    [ErpAnnotations.DataOwner] = "product-team",
                },
            },
        };
        var schema = CoreDocument();
        schema["properties"]!["address"] = new JsonObject
        {
            ["$ref"] = "https://erplight.develapp.ai/schemas/Products/Address/1.0.0",
            [ErpAnnotations.DataOwner] = "product-team",
        };

        // Act
        var findings = SchemaDriftGate.Check(new[]
        {
            Core(schema: schema),
            new RegisteredSchema("Products", "Address", SchemaLayer.Core, "1.0.0", address),
        });

        // Assert
        Assert.Empty(findings);
    }

    [Fact]
    public void Check_LocalRef_IsAllowed()
    {
        // Arrange: a fragment ref stays inside the same document.
        var schema = CoreDocument();
        schema["properties"]!["address"] = new JsonObject
        {
            ["$ref"] = "#/properties/name",
            [ErpAnnotations.DataOwner] = "product-team",
        };

        // Act
        var findings = SchemaDriftGate.Check(new[] { Core(schema: schema) });

        // Assert
        Assert.Empty(findings);
    }

    [Fact]
    public void Check_RefCycle_IsFlagged()
    {
        // Arrange: two registered documents reference each other.
        var first = CoreDocument();
        first["properties"]!["address"] = new JsonObject
        {
            ["$ref"] = "https://erplight.develapp.ai/schemas/Products/Address/1.0.0",
            [ErpAnnotations.DataOwner] = "product-team",
        };
        var second = new JsonObject
        {
            ["$id"] = "https://erplight.develapp.ai/schemas/Products/Address/1.0.0",
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["owner"] = new JsonObject
                {
                    ["$ref"] = "https://erplight.develapp.ai/schemas/Products/Product/1.0.0",
                    [ErpAnnotations.DataOwner] = "product-team",
                },
            },
        };

        // Act
        var findings = SchemaDriftGate.Check(new[]
        {
            Core(schema: first),
            new RegisteredSchema("Products", "Address", SchemaLayer.Core, "1.0.0", second),
        });

        // Assert
        var finding = Assert.Single(findings);
        Assert.Equal("ref-cycle", finding.Code);
        Assert.Contains("$ref graph has a cycle", finding.Message);
    }

    [Fact]
    public void Check_NestedPersonalDataField_IsFlaggedWithFullPointer()
    {
        // Arrange: a personal-data field hidden inside a nested object.
        var schema = CoreDocument();
        schema["properties"]!["contact"] = new JsonObject
        {
            ["type"] = "object",
            [ErpAnnotations.DataOwner] = "product-team",
            ["properties"] = new JsonObject
            {
                ["email"] = new JsonObject
                {
                    ["type"] = "string",
                    [ErpAnnotations.DataOwner] = "product-team",
                },
            },
        };

        // Act
        var findings = SchemaDriftGate.Check(new[] { Core(schema: schema) });

        // Assert
        var finding = Assert.Single(findings);
        Assert.Equal("missing-personal-data-annotation", finding.Code);
        Assert.Equal("properties/contact/properties/email", finding.TargetPath);
    }

    [Fact]
    public void Check_AdditiveMinorBump_IsAllowed()
    {
        // Arrange: v1.1.0 only adds a property; a minor bump is additive.
        var next = CoreDocument("1.1.0");
        next["properties"]!["sku"] = new JsonObject
        {
            ["type"] = "string",
            [ErpAnnotations.DataOwner] = "product-team",
        };

        // Act
        var findings = SchemaDriftGate.Check(new[] { Core(), Core(version: "1.1.0", schema: next) });

        // Assert
        Assert.Empty(findings);
    }

    [Fact]
    public void Check_RemovalWithoutDeprecationRecord_IsFlagged()
    {
        // Arrange: v2.0.0 removes "name"; a major bump needs a deprecation record.
        var next = CoreDocument("2.0.0");
        ((JsonObject)next["properties"]!).Remove("name");

        // Act
        var findings = SchemaDriftGate.Check(new[] { Core(), Core(version: "2.0.0", schema: next) });

        // Assert
        Assert.Contains(findings, finding => finding.Code == "invalid-version-bump");
    }

    [Fact]
    public void Check_RemovalWithDeprecationRecord_IsAllowed()
    {
        // Arrange: the same removal, now with the audited deprecation record.
        var next = CoreDocument("2.0.0");
        ((JsonObject)next["properties"]!).Remove("name");

        // Act
        var findings = SchemaDriftGate.Check(new[]
        {
            Core(),
            new RegisteredSchema(
                "Products", "Product", SchemaLayer.Core, "2.0.0", next,
                new[] { new DeprecationRecord("name", "Replaced by sku.") }),
        });

        // Assert
        Assert.Empty(findings);
    }

    [Fact]
    public void Check_InvalidVersion_IsFlaggedNotThrown()
    {
        // Arrange: a malformed version cannot break the gate, only fail it.
        // Act
        var findings = SchemaDriftGate.Check(new[]
        {
            Core(),
            Core(version: "1.2", schema: CoreDocument("1.0.0")),
        });

        // Assert
        Assert.Contains(findings, finding => finding.Code == "invalid-version");
    }

    [Fact]
    public void Check_OverlayEvolution_IsGatedPerLayer()
    {
        // Arrange: an industry overlay evolves independently of the core and
        // its removal needs its own deprecation record.
        var first = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["tolerance"] = new JsonObject { ["type"] = "number", ["maximum"] = 5 },
            },
        };
        var second = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["material"] = new JsonObject { ["type"] = "string" },
            },
        };

        // Act: v2.0.0 removed "tolerance" without a deprecation record.
        var findings = SchemaDriftGate.Check(new[]
        {
            new RegisteredSchema("Products", "Product", SchemaLayer.Industry, "1.0.0", first),
            new RegisteredSchema("Products", "Product", SchemaLayer.Industry, "2.0.0", second),
        });

        // Assert
        Assert.Contains(findings, finding => finding.Code == "invalid-version-bump");
    }
}
