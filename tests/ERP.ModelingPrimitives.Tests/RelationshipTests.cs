using System.Text.Json.Nodes;

namespace ERP.ModelingPrimitives.Tests;

/// <summary>Tests for the relationship engine (TDS v3.0 section 6.3).</summary>
public sealed class RelationshipTests
{
    private static readonly Guid Acme = Guid.Parse("30000000-0000-0000-0000-000000000001");
    private static readonly Guid Globex = Guid.Parse("30000000-0000-0000-0000-000000000002");
    private static readonly DateOnly Jan1 = new(2026, 1, 1);
    private static readonly DateOnly Jun30 = new(2026, 6, 30);
    private static readonly DateOnly Dec31 = new(2026, 12, 31);

    private static Relationship SupplierOf(DateOnly? validTo = null)
    {
        return new Relationship(Acme, Globex, "supplier-of", Jan1, validTo,
            new JsonObject { ["payment-terms"] = "net30" });
    }

    [Fact]
    public void ValidateParties_RefusesSelfRelationship()
    {
        // Arrange
        var relationship = new Relationship(Acme, Acme, "partner-of", Jan1);

        // Act
        var decision = Relationships.ValidateParties(relationship);

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("cannot relate to itself", decision.Reason);
    }

    [Fact]
    public void ValidatePeriod_RefusesEndBeforeStart()
    {
        // Act
        var decision = Relationships.ValidatePeriod(Dec31, Jun30);

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("ends before it starts", decision.Reason);
    }

    [Fact]
    public void ValidatePeriod_AllowsOpenEnded()
    {
        // Act
        var decision = Relationships.ValidatePeriod(Jan1, null);

        // Assert
        Assert.True(decision.Allowed);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void Validate_ChecksPartiesThenPeriod()
    {
        // Act: legal parties but a broken period.
        var decision = Relationships.Validate(new Relationship(Acme, Globex, "supplier-of", Dec31, Jun30));

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("ends before it starts", decision.Reason);
    }

    [Fact]
    public void IsEffectiveOn_FollowsThePeriod()
    {
        // Arrange
        var relationship = SupplierOf(Jun30);

        // Act & Assert
        Assert.True(relationship.IsEffectiveOn(Jun30));
        Assert.False(relationship.IsEffectiveOn(new DateOnly(2026, 7, 1)));
        Assert.False(relationship.IsEffectiveOn(new DateOnly(2025, 12, 31)));
    }

    [Fact]
    public void Overlaps_DetectsOverlappingPeriods()
    {
        // Act: [Jan1..Jun30] vs [Jun30..Dec31] share Jun30, bounds inclusive.
        var overlaps = Relationships.Overlaps(Jan1, Jun30, Jun30, Dec31);

        // Assert
        Assert.True(overlaps);
    }

    [Fact]
    public void Overlaps_AllowsAdjacentPeriods()
    {
        // Act: [Jan1..Jun29] vs [Jun30..Dec31] do not share a day.
        var overlaps = Relationships.Overlaps(Jan1, new DateOnly(2026, 6, 29), Jun30, Dec31);

        // Assert
        Assert.False(overlaps);
    }

    [Fact]
    public void Overlaps_TreatsNullEndAsOpenEnded()
    {
        // Act: an open-ended period overlaps any later start.
        var overlaps = Relationships.Overlaps(Jan1, null, Dec31, null);

        // Assert
        Assert.True(overlaps);
    }

    [Fact]
    public void ValidateCardinality_RefusesAtDeclaredMaximum()
    {
        // Arrange: parent-of allows one holder.
        var type = new RelationshipType("parent-of", InverseCode: "child-of", MaxCardinality: 1);

        // Act
        var decision = Relationships.ValidateCardinality(type, currentCount: 1);

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("declared maximum", decision.Reason);
    }

    [Fact]
    public void ValidateCardinality_AllowsBelowMaximum()
    {
        // Arrange
        var type = new RelationshipType("supplier-of", MaxCardinality: 5);

        // Act
        var decision = Relationships.ValidateCardinality(type, currentCount: 4);

        // Assert
        Assert.True(decision.Allowed);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void ValidateCardinality_AllowsUnlimitedTypes()
    {
        // Arrange: no maximum declared.
        var type = new RelationshipType("refers-to");

        // Act
        var decision = Relationships.ValidateCardinality(type, currentCount: 100);

        // Assert
        Assert.True(decision.Allowed);
    }

    [Fact]
    public void InverseOf_ReturnsDeclaredInverse()
    {
        // Arrange: asymmetric type with a declared inverse.
        var type = new RelationshipType("parent-of", InverseCode: "child-of");

        // Act
        var inverse = Relationships.InverseOf(type);

        // Assert
        Assert.Equal("child-of", inverse);
    }

    [Fact]
    public void InverseOf_SymmetricTypeIsItsOwnInverse()
    {
        // Arrange
        var type = new RelationshipType("partner-of");

        // Act
        var inverse = Relationships.InverseOf(type);

        // Assert
        Assert.Equal("partner-of", inverse);
    }
}
