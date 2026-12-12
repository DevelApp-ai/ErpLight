namespace ERP.ModelingPrimitives.Tests;

/// <summary>Tests for the data ownership engine (TDS v3.0 section 6.8).</summary>
public sealed class DataOwnershipTests
{
    private static readonly DataOwner Finance = new("finance-team", "Finance", Team: "master data");
    private static readonly DataOwner Sales = new("sales-team", "Sales");

    private static IReadOnlyList<DataOwner> Owners() => new[] { Finance, Sales };

    private static IReadOnlyList<Derivation> Registry() => new[]
    {
        new Derivation(
            "party/email",
            new[] { "order/confirmationEmail", "invoice/billingEmail" },
            Transform: null,
            Version: "1.0.0"),
        new Derivation(
            "party/email",
            new[] { "marketing/contactEmail" },
            Transform: "lowercase",
            Version: "1.0.0")
    };

    [Fact]
    public void ResolveOwner_ReturnsRegistryEntry()
    {
        // Act
        var owner = DataOwnership.ResolveOwner("finance-team", Owners());

        // Assert
        Assert.Equal("Finance", owner.Role);
        Assert.Equal("master data", owner.Team);
    }

    [Fact]
    public void ResolveOwner_ThrowsForUnknownOwner()
    {
        // Act & Assert
        Assert.Throws<KeyNotFoundException>(() => DataOwnership.ResolveOwner("nope", Owners()));
    }

    [Fact]
    public void ValidateWrite_RefusesDerivedFieldWithSourceLink()
    {
        // Act
        var decision = DataOwnership.ValidateWrite("invoice/billingEmail", Registry());

        // Assert: "correct at the source" with the owning field named for the UI link.
        Assert.False(decision.Allowed);
        Assert.Contains("'party/email'", decision.Reason);
        Assert.Contains("correct it at the source", decision.Reason);
    }

    [Fact]
    public void ValidateWrite_AllowsPlainFields()
    {
        // Act
        var decision = DataOwnership.ValidateWrite("order/orderNo", Registry());

        // Assert
        Assert.True(decision.Allowed);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void ValidateDerivedFrom_AllowsRegisteredSource()
    {
        // Act
        var decision = DataOwnership.ValidateDerivedFrom("party/email", Registry());

        // Assert
        Assert.True(decision.Allowed);
    }

    [Fact]
    public void ValidateDerivedFrom_RefusesUnregisteredSource()
    {
        // Act
        var decision = DataOwnership.ValidateDerivedFrom("party/phone", Registry());

        // Assert
        Assert.False(decision.Allowed);
        Assert.Contains("not a registered source", decision.Reason);
    }

    [Fact]
    public void PlanPropagation_ListsTargetsAcrossDerivations()
    {
        // Act
        var targets = DataOwnership.PlanPropagation("party/email", Registry());

        // Assert: registry order, transforms carried through.
        Assert.Equal(3, targets.Count);
        Assert.Equal("order/confirmationEmail", targets[0].TargetPath);
        Assert.Equal("marketing/contactEmail", targets[2].TargetPath);
        Assert.Equal("lowercase", targets[2].Transform);
    }

    [Fact]
    public void PlanPropagation_EmptyForUnknownSource()
    {
        // Act
        var targets = DataOwnership.PlanPropagation("party/phone", Registry());

        // Assert
        Assert.Empty(targets);
    }

    [Fact]
    public void FindStaleCopies_ReportsOutOfDateCopies()
    {
        // Arrange: the source changed to a new value; one copy caught up, one did not.
        var copies = new[]
        {
            new DerivedCopy("order/confirmationEmail", "new@example.org"),
            new DerivedCopy("invoice/billingEmail", "old@example.org"),
            new DerivedCopy("marketing/contactEmail", "new@example.org")
        };

        // Act
        var stale = DataOwnership.FindStaleCopies("party/email", "new@example.org", copies, Registry());

        // Assert
        Assert.Equal(new[] { "invoice/billingEmail" }, stale);
    }

    [Fact]
    public void FindStaleCopies_EmptyWhenCaughtUp()
    {
        // Arrange: every registered copy matches the source.
        var copies = new[]
        {
            new DerivedCopy("order/confirmationEmail", "new@example.org"),
            new DerivedCopy("invoice/billingEmail", "new@example.org"),
            new DerivedCopy("marketing/contactEmail", "new@example.org")
        };

        // Act
        var stale = DataOwnership.FindStaleCopies("party/email", "new@example.org", copies, Registry());

        // Assert
        Assert.Empty(stale);
    }

    [Fact]
    public void FindStaleCopies_ReportsMissingCopies()
    {
        // Arrange: one registered copy has no value reported at all.
        var copies = new[] { new DerivedCopy("order/confirmationEmail", "new@example.org") };

        // Act
        var stale = DataOwnership.FindStaleCopies("party/email", "new@example.org", copies, Registry());

        // Assert: unreported registered copies count as stale.
        Assert.Contains("invoice/billingEmail", stale);
        Assert.Contains("marketing/contactEmail", stale);
    }
}
