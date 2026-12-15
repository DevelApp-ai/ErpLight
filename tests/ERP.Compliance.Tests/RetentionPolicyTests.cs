using Xunit;

namespace ERP.Compliance.Tests;

public sealed class RetentionPolicyTests
{
    [Fact]
    public void Constructor_RejectsDuplicateClasses()
    {
        // Arrange
        var policies = new[]
        {
            new RetentionPolicy("contact-default", 365, "contract", null),
            new RetentionPolicy("contact-default", 90, null, null)
        };

        // Act + Assert
        Assert.Throws<ArgumentException>(() => new RetentionPolicyTable(policies));
    }

    [Fact]
    public void Constructor_RejectsNegativeRetentionDays()
    {
        // Arrange
        var policies = new[] { new RetentionPolicy("contact-default", -1, null, null) };

        // Act + Assert
        Assert.Throws<ArgumentOutOfRangeException>(() => new RetentionPolicyTable(policies));
    }

    [Fact]
    public void Resolve_ReturnsThePolicyOfTheClass()
    {
        // Arrange
        var policy = new RetentionPolicy("contact-default", 365, "contract", "Contact data kept for the contract period.");
        var table = new RetentionPolicyTable(new[] { policy });

        // Act
        var resolved = table.Resolve("contact-default");

        // Assert
        Assert.Equal(policy, resolved);
    }

    [Fact]
    public void Resolve_ThrowsOnUnknownClass()
    {
        // Arrange
        var table = new RetentionPolicyTable(new[] { new RetentionPolicy("contact-default", 365, null, null) });

        // Act + Assert
        Assert.Throws<KeyNotFoundException>(() => table.Resolve("unknown"));
    }

    [Fact]
    public void TryResolve_ReturnsFalseForUnknownClass()
    {
        // Arrange
        var table = new RetentionPolicyTable(new[] { new RetentionPolicy("contact-default", 365, null, null) });

        // Act
        var found = table.TryResolve("unknown", out var policy);

        // Assert
        Assert.False(found);
        Assert.Null(policy);
    }

    [Fact]
    public void Policies_ListsClassesInOrder()
    {
        // Arrange
        var table = new RetentionPolicyTable(new[]
        {
            new RetentionPolicy("z-class", 30, null, null),
            new RetentionPolicy("a-class", 365, null, null)
        });

        // Act
        var classes = table.Policies.Select(p => p.RetentionClass).ToList();

        // Assert
        Assert.Equal(new[] { "a-class", "z-class" }, classes);
    }

    [Fact]
    public void Evaluate_ComputesDueOnFromCreatedOnPlusRetentionDays()
    {
        // Arrange
        var table = new RetentionPolicyTable(new[]
        {
            new RetentionPolicy("contact-default", 365, "contract", null)
        });

        // Act
        var evaluation = RetentionClock.Evaluate(table, "contact-default", new DateOnly(2026, 1, 1));

        // Assert
        Assert.Equal("contact-default", evaluation.RetentionClass);
        Assert.Equal(365, evaluation.RetentionDays);
        Assert.Equal("contract", evaluation.LegalBasis);
        Assert.Equal(new DateOnly(2026, 12, 31), evaluation.DueOn);
    }

    [Fact]
    public void Evaluate_ZeroRetentionDays_IsDueOnTheCreatedDate()
    {
        // Arrange
        var table = new RetentionPolicyTable(new[]
        {
            new RetentionPolicy("ephemeral", 0, null, null)
        });
        var createdOn = new DateOnly(2026, 12, 15);

        // Act
        var evaluation = RetentionClock.Evaluate(table, "ephemeral", createdOn);

        // Assert
        Assert.Equal(createdOn, evaluation.DueOn);
    }

    [Fact]
    public void Evaluate_ThrowsOnUnknownClass()
    {
        // Arrange
        var table = new RetentionPolicyTable(new[] { new RetentionPolicy("contact-default", 365, null, null) });

        // Act + Assert
        Assert.Throws<KeyNotFoundException>(() => RetentionClock.Evaluate(table, "unknown", new DateOnly(2026, 1, 1)));
    }

    [Fact]
    public void IsPastRetention_TrueOnTheDueDateAndAfter_FalseBefore()
    {
        // Arrange
        var dueOn = new DateOnly(2026, 12, 31);
        var evaluation = new RetentionEvaluation("contact-default", 365, null, dueOn);

        // Act + Assert
        Assert.False(evaluation.IsPastRetention(new DateOnly(2026, 12, 30)));
        Assert.True(evaluation.IsPastRetention(dueOn));
        Assert.True(evaluation.IsPastRetention(new DateOnly(2027, 1, 1)));
    }
}
