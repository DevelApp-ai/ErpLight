using System.Text.Json.Nodes;

namespace ERP.ModelingPrimitives.Tests;

/// <summary>Tests for the status state machine (TDS v3.0 section 6.5).</summary>
public sealed class StatusMachineTests
{
    private static StatusMachine OrderMachine()
    {
        return StatusMachine.Of(
            new StatusTransition("draft", "open"),
            new StatusTransition("open", "shipped", Guard: "carrier-set",
                SideEffects: new[] { "order.shipped", "warehouse.pick" }),
            new StatusTransition("shipped", "closed", SideEffects: new[] { "order.closed" }),
            new StatusTransition("open", "cancelled"));
    }

    private static JsonObject InstanceWithCarrier()
    {
        return new JsonObject { ["carrier"] = "DHL", ["total"] = 1200 };
    }

    [Fact]
    public void Constructor_RejectsDuplicateTransition()
    {
        // Act & Assert
        var ex = Assert.Throws<ArgumentException>(
            () => StatusMachine.Of(
                new StatusTransition("a", "b"),
                new StatusTransition("a", "b")));
        Assert.Contains("duplicate transition a -> b", ex.Message);
    }

    [Fact]
    public void Constructor_RejectsEmptyStatus()
    {
        // Act & Assert
        Assert.Throws<ArgumentException>(
            () => StatusMachine.Of(new StatusTransition(" ", "b")));
    }

    [Fact]
    public void LegalTargets_ListsDeclaredTargets()
    {
        // Act
        var targets = OrderMachine().LegalTargets("open");

        // Assert: declaration order, no duplicates from other sources.
        Assert.Equal(new[] { "shipped", "cancelled" }, targets);
    }

    [Fact]
    public void LegalTargets_EmptyForUnknownStatus()
    {
        // Act
        var targets = OrderMachine().LegalTargets("retired");

        // Assert
        Assert.Empty(targets);
    }

    [Fact]
    public void CanTransition_FollowsTheTable()
    {
        // Act
        var machine = OrderMachine();

        // Assert
        Assert.True(machine.CanTransition("draft", "open"));
        Assert.False(machine.CanTransition("draft", "closed"));
    }

    [Fact]
    public void Evaluate_AllowsUnconditionalTransition()
    {
        // Act: no guard declared, no instance needed.
        var decision = OrderMachine().Evaluate("draft", "open");

        // Assert
        Assert.True(decision.Allowed);
        Assert.Null(decision.Guard);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void Evaluate_RefusesIllegalTransition()
    {
        // Act
        var decision = OrderMachine().Evaluate("draft", "closed");

        // Assert: the refusal names the legal targets so the UI can offer them.
        Assert.False(decision.Allowed);
        Assert.Contains("not a legal transition", decision.Reason);
        Assert.Contains("open", decision.Reason);
    }

    [Fact]
    public void Evaluate_AllowsWhenGuardSatisfied()
    {
        // Arrange: the guard reads the carrier off the instance.
        IReadOnlyDictionary<string, Func<JsonObject?, StatusGuardResult>> guards =
            new Dictionary<string, Func<JsonObject?, StatusGuardResult>>
            {
                ["carrier-set"] = instance => instance?["carrier"] is not null
                    ? StatusGuardResult.Pass()
                    : StatusGuardResult.Fail("the order has no carrier set")
            };

        // Act
        var decision = OrderMachine().Evaluate("open", "shipped", InstanceWithCarrier(), guards);

        // Assert: the decision carries the evaluated guard name.
        Assert.True(decision.Allowed);
        Assert.Equal("carrier-set", decision.Guard);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void Evaluate_RefusesWhenGuardUnmet()
    {
        // Arrange
        IReadOnlyDictionary<string, Func<JsonObject?, StatusGuardResult>> guards =
            new Dictionary<string, Func<JsonObject?, StatusGuardResult>>
            {
                ["carrier-set"] = instance => instance?["carrier"] is not null
                    ? StatusGuardResult.Pass()
                    : StatusGuardResult.Fail("the order has no carrier set")
            };

        // Act: the instance has no carrier.
        var decision = OrderMachine().Evaluate("open", "shipped", new JsonObject(), guards);

        // Assert: the guard's explanation surfaces verbatim for the pre-check preview.
        Assert.False(decision.Allowed);
        Assert.Equal("carrier-set", decision.Guard);
        Assert.Equal("the order has no carrier set", decision.Reason);
    }

    [Fact]
    public void Evaluate_FailsClosedWithoutEvaluator()
    {
        // Act: the transition declares carrier-set but no evaluator is registered.
        var decision = OrderMachine().Evaluate("open", "shipped", InstanceWithCarrier(), guards: null);

        // Assert
        Assert.False(decision.Allowed);
        Assert.Equal("carrier-set", decision.Guard);
        Assert.Contains("no registered evaluator", decision.Reason);
    }

    [Fact]
    public void SideEffects_ReturnDeclaredKeys()
    {
        // Act
        var effects = OrderMachine().SideEffects("open", "shipped");

        // Assert
        Assert.Equal(new[] { "order.shipped", "warehouse.pick" }, effects);
    }

    [Fact]
    public void SideEffects_EmptyWhenNoneOrUndeclared()
    {
        // Act
        var machine = OrderMachine();

        // Assert
        Assert.Empty(machine.SideEffects("draft", "open"));
        Assert.Empty(machine.SideEffects("closed", "draft"));
    }
}
