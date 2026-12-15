using Xunit;

namespace ERP.Compliance.Tests;

public sealed class ErasurePlannerTests
{
    private static readonly DateTimeOffset PlannedAt = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static PersonalDataEntry Entry(string module, string entity, string path, string category)
    {
        return new PersonalDataEntry(module, entity, path, category, null, null);
    }

    [Fact]
    public void Build_AnonymizesContactData()
    {
        // Arrange
        var entries = new[] { Entry("party", "contactMechanism", "email", "contact") };

        // Act
        var plan = ErasurePlanner.Build("party-1", null, entries, (_, _) => false, PlannedAt);

        // Assert
        var step = Assert.Single(plan.Steps);
        Assert.Equal(ErasureAction.Anonymize, step.Action);
        Assert.Equal("party", step.Module);
        Assert.Equal("contactMechanism", step.Entity);
        Assert.Contains("anonymized", step.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_TombstonesIdentifiers()
    {
        // Arrange
        var entries = new[] { Entry("party", "person", "externalId", "identifier") };

        // Act
        var plan = ErasurePlanner.Build("party-1", null, entries, (_, _) => false, PlannedAt);

        // Assert
        var step = Assert.Single(plan.Steps);
        Assert.Equal(ErasureAction.Tombstone, step.Action);
    }

    [Theory]
    [InlineData("sensitive")]
    [InlineData("special-category")]
    public void Build_DeletesSensitiveAndSpecialCategoryData(string category)
    {
        // Arrange
        var entries = new[] { Entry("hr", "employee", "healthNotes", category) };

        // Act
        var plan = ErasurePlanner.Build("party-1", null, entries, (_, _) => false, PlannedAt);

        // Assert
        var step = Assert.Single(plan.Steps);
        Assert.Equal(ErasureAction.Delete, step.Action);
    }

    [Fact]
    public void Build_RetainsEveryFieldOfAnEntityUnderLegalHold()
    {
        // Arrange
        var entries = new[]
        {
            Entry("orders", "invoice", "buyerEmail", "identifier"),
            Entry("orders", "invoice", "buyerName", "identifier"),
            Entry("party", "person", "email", "contact")
        };

        // Act
        var plan = ErasurePlanner.Build("party-1", null, entries, (module, entity) => module == "orders", PlannedAt);

        // Assert
        Assert.Equal(3, plan.Steps.Count);
        var invoiceSteps = plan.Steps.Where(s => s.Entity == "invoice").ToList();
        Assert.Equal(2, invoiceSteps.Count);
        Assert.All(invoiceSteps, s => Assert.Equal(ErasureAction.Retain, s.Action));
        Assert.All(invoiceSteps, s => Assert.StartsWith("Legal hold", s.Reason, StringComparison.Ordinal));
        var personStep = Assert.Single(plan.Steps, s => s.Entity == "person");
        Assert.Equal(ErasureAction.Anonymize, personStep.Action);
    }

    [Fact]
    public void Build_AlwaysIncludesTheStandardSecondaryStores()
    {
        // Arrange
        var entries = new[] { Entry("party", "person", "email", "contact") };

        // Act
        var plan = ErasurePlanner.Build("party-1", null, entries, (_, _) => false, PlannedAt);

        // Assert
        Assert.Equal(2, plan.SecondaryStores.Count);
        Assert.Contains(plan.SecondaryStores, s => s.Store == "outbox-history");
        Assert.Contains(plan.SecondaryStores, s => s.Store == "backups");
    }

    [Fact]
    public void Build_PlansOneStepPerEntry()
    {
        // Arrange
        var entries = new[]
        {
            Entry("party", "person", "email", "contact"),
            Entry("party", "person", "name", "identifier"),
            Entry("hr", "employee", "cpr", "sensitive")
        };

        // Act
        var plan = ErasurePlanner.Build("party-1", null, entries, (_, _) => false, PlannedAt);

        // Assert
        Assert.Equal(3, plan.Steps.Count);
        Assert.Equal(
            new[] { ("party", "person", "email"), ("party", "person", "name"), ("hr", "employee", "cpr") },
            plan.Steps.Select(s => (s.Module, s.Entity, s.Path)).ToArray());
    }

    [Fact]
    public void Build_ThrowsOnNullEntries()
    {
        // Arrange
        IReadOnlyList<PersonalDataEntry>? entries = null;

        // Act + Assert
        Assert.Throws<ArgumentNullException>(
            () => ErasurePlanner.Build("party-1", null, entries!, (_, _) => false, PlannedAt));
    }

    [Fact]
    public void Build_ThrowsOnBlankSubjectRef()
    {
        // Arrange
        var entries = new[] { Entry("party", "person", "email", "contact") };

        // Act + Assert
        Assert.Throws<ArgumentException>(
            () => ErasurePlanner.Build(" ", null, entries, (_, _) => false, PlannedAt));
    }

    [Fact]
    public void IsFullyBlocked_TrueWhenAllStepsAreRetained()
    {
        // Arrange
        var entries = new[] { Entry("orders", "invoice", "buyerEmail", "identifier") };
        var plan = ErasurePlanner.Build("party-1", null, entries, (_, _) => true, PlannedAt);

        // Act + Assert
        Assert.True(plan.IsFullyBlocked);
    }

    [Fact]
    public void IsFullyBlocked_FalseWhenAnyStepExecutes()
    {
        // Arrange
        var entries = new[] { Entry("party", "person", "email", "contact") };
        var plan = ErasurePlanner.Build("party-1", null, entries, (_, _) => false, PlannedAt);

        // Act + Assert
        Assert.False(plan.IsFullyBlocked);
    }

    [Fact]
    public void IsFullyBlocked_FalseOnAnEmptyPlan()
    {
        // Arrange
        var plan = ErasurePlanner.Build("party-1", null, Array.Empty<PersonalDataEntry>(), (_, _) => false, PlannedAt);

        // Act + Assert
        Assert.False(plan.IsFullyBlocked);
    }
}
