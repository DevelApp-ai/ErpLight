using System.Text.Json.Nodes;
using ERP.Host.Data;
using ERP.Host.Services.Modeling;
using ERP.ModelingPrimitives;
using ERP.SharedKernel.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Unit tests for the decision-table host service (TDS v3.0 section 6.7,
/// milestone M17): registration as versioned registry data (validation
/// refusals, slot replacement, the outbox update event), the effective
/// table resolution with the tenant overlay (tenant versions over the
/// shared base, highest published version, drafts skipped), and
/// evaluation through the primitives evaluator with the stored documents
/// exercising the full serialize and deserialize round trip.
/// </summary>
public class ModelingRulesServiceTests
{
    private static readonly Guid TenantA = new("11111111-1111-1111-1111-111111111111");

    private static JsonObject Instance(string json)
        => (JsonObject)JsonNode.Parse(json)!;

    private static DecisionTable SetupMatrix(
        int version = 1,
        string? tenantId = null,
        bool isPublished = true)
        => new(
            "Manufacturing Setup Matrix",
            new[]
            {
                new DecisionInput("partFamily", DecisionValueType.String, Required: true),
                new DecisionInput("orderQuantity", DecisionValueType.Number, Required: true),
            },
            new[] { "setupMinutes", "line" },
            new[]
            {
                new DecisionRule(
                    new[]
                    {
                        new DecisionCondition("partFamily", DecisionMatchKind.Equals, Value: "housing"),
                        new DecisionCondition("orderQuantity", DecisionMatchKind.Between, Min: "1", Max: "99"),
                    },
                    new[]
                    {
                        new DecisionOutputCell("setupMinutes", "30"),
                        new DecisionOutputCell("line", "A"),
                    },
                    Id: "housing-small"),
                new DecisionRule(
                    new[]
                    {
                        new DecisionCondition("partFamily", DecisionMatchKind.Equals, Value: "housing"),
                        new DecisionCondition("orderQuantity", DecisionMatchKind.GreaterOrEqual, Value: "100"),
                    },
                    new[]
                    {
                        new DecisionOutputCell("setupMinutes", "45"),
                        new DecisionOutputCell("line", "A"),
                    },
                    Id: "housing-large"),
                new DecisionRule(
                    new[]
                    {
                        new DecisionCondition(
                            "partFamily",
                            DecisionMatchKind.InSet,
                            Values: new[] { "shaft", "gear" }),
                    },
                    new[]
                    {
                        new DecisionOutputCell("setupMinutes", "20"),
                        new DecisionOutputCell("line", "B"),
                    },
                    Id: "rotational"),
                new DecisionRule(
                    new[] { new DecisionCondition("partFamily", DecisionMatchKind.Any) },
                    new[]
                    {
                        new DecisionOutputCell("setupMinutes", "15"),
                        new DecisionOutputCell("line", "C"),
                    },
                    Id: "default"),
            },
            Version: version,
            TenantId: tenantId,
            IsPublished: isPublished);

    private static DecisionTable ScrapAllowance(int version = 1, string? tenantId = null)
        => new(
            "Scrap Allowance",
            new[] { new DecisionInput("material", DecisionValueType.String, Required: true) },
            new[] { "scrapPercent" },
            new[]
            {
                new DecisionRule(
                    new[] { new DecisionCondition("material", DecisionMatchKind.Equals, Value: "steel") },
                    new[] { new DecisionOutputCell("scrapPercent", "2.5") },
                    Id: "steel"),
                new DecisionRule(
                    new[] { new DecisionCondition("material", DecisionMatchKind.Equals, Value: "aluminum") },
                    new[] { new DecisionOutputCell("scrapPercent", "3") },
                    Id: "aluminum"),
                new DecisionRule(
                    new[] { new DecisionCondition("material", DecisionMatchKind.Any) },
                    new[] { new DecisionOutputCell("scrapPercent", "0.5") },
                    Id: "default"),
            },
            HitPolicy: DecisionHitPolicy.Collect,
            Aggregation: DecisionAggregation.Sum,
            Version: version,
            TenantId: tenantId);

    private static DecisionTable Discount(
        string percent,
        int version = 1,
        string? tenantId = null,
        bool isPublished = true)
        => new(
            "Discount 2026.Q4",
            new[] { new DecisionInput("tier", DecisionValueType.String, Required: true) },
            new[] { "discount" },
            new[]
            {
                new DecisionRule(
                    new[] { new DecisionCondition("tier", DecisionMatchKind.Equals, Value: "B") },
                    new[] { new DecisionOutputCell("discount", percent) },
                    Id: "tier-b"),
            },
            Version: version,
            TenantId: tenantId,
            IsPublished: isPublished);

    private sealed class Harness
    {
        public DbContextOptions<ModelingDbContext> Options { get; }

        public ModelingDbContext Database { get; }

        public Mock<IIntegrationEventBus> EventBus { get; }

        public List<IntegrationEvent> Published { get; }

        public DecisionTableService Rules { get; }

        public DecisionTableService FreshRules()
            => new(
                new ModelingDbContext(Options),
                EventBus.Object,
                NullLogger<DecisionTableService>.Instance);

        public Harness()
        {
            Options = new DbContextOptionsBuilder<ModelingDbContext>()
                .UseInMemoryDatabase("modeling-rules-" + Guid.NewGuid().ToString("N"))
                .Options;
            Database = new ModelingDbContext(Options);
            EventBus = new Mock<IIntegrationEventBus>();
            Published = new List<IntegrationEvent>();
            EventBus
                .Setup(bus => bus.PublishAsync(It.IsAny<IntegrationEvent>(), It.IsAny<CancellationToken>()))
                .Callback<IntegrationEvent, CancellationToken>((integrationEvent, _) => Published.Add(integrationEvent))
                .Returns(Task.CompletedTask);
            Rules = new DecisionTableService(Database, EventBus.Object, NullLogger<DecisionTableService>.Instance);
        }
    }

    // Registration.

    [Fact]
    public async Task Register_StoresVersionedRow()
    {
        // Arrange
        var harness = new Harness();
        var table = SetupMatrix();

        // Act
        await harness.Rules.RegisterAsync(table);

        // Assert
        var row = Assert.Single(harness.Database.DecisionTables);
        Assert.Equal("Manufacturing Setup Matrix", row.Code);
        Assert.Equal(1, row.Version);
        Assert.Null(row.TenantId);
        Assert.True(row.IsPublished);
        Assert.NotEmpty(row.DefinitionJson);
    }

    [Fact]
    public async Task Register_InvalidTable_RefusedWithJoinedIssues()
    {
        // Arrange
        var harness = new Harness();
        var table = new DecisionTable(
            "Broken",
            new[] { new DecisionInput("tier") },
            new[] { "discount", "discount" },
            new[]
            {
                new DecisionRule(
                    new[] { new DecisionCondition("tier", DecisionMatchKind.Equals, Value: "B") },
                    new[] { new DecisionOutputCell("discount", "5") }),
            });

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Rules.RegisterAsync(table));

        // Assert
        Assert.Contains("duplicate output 'discount'", exception.Message);
        Assert.Empty(harness.Database.DecisionTables);
        Assert.Empty(harness.Published);
    }

    [Fact]
    public async Task Register_ReplacesSameSlotInPlace()
    {
        // Arrange
        var harness = new Harness();
        await harness.Rules.RegisterAsync(Discount("5"));
        var replacement = Discount("7");

        // Act
        await harness.Rules.RegisterAsync(replacement);

        // Assert
        var row = Assert.Single(harness.Database.DecisionTables);
        Assert.Contains("\"7\"", row.DefinitionJson);
        Assert.Equal(2, harness.Published.Count);
    }

    [Fact]
    public async Task Register_InvalidTenantId_Refused()
    {
        // Arrange
        var harness = new Harness();
        var table = Discount("5", tenantId: "not-a-guid");

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.Rules.RegisterAsync(table));

        // Assert
        Assert.Contains("must be a GUID", exception.Message);
        Assert.Empty(harness.Database.DecisionTables);
        Assert.Empty(harness.Published);
    }

    [Fact]
    public async Task Register_EmitsDecisionTableUpdatedEvent()
    {
        // Arrange
        var harness = new Harness();
        var table = Discount("5", version: 2, tenantId: TenantA.ToString());

        // Act
        await harness.Rules.RegisterAsync(table);

        // Assert
        var published = Assert.IsType<DecisionTableUpdatedEvent>(Assert.Single(harness.Published));
        Assert.Equal("Discount 2026.Q4", published.Code);
        Assert.Equal(2, published.Version);
        Assert.Equal(TenantA, published.TenantId);
        Assert.True(published.IsPublished);
    }

    // Effective table resolution.

    [Fact]
    public async Task GetEffective_ResolvesHighestPublishedVersion()
    {
        // Arrange
        var harness = new Harness();
        await harness.Rules.RegisterAsync(Discount("5", version: 1));
        await harness.Rules.RegisterAsync(Discount("6", version: 2, isPublished: false));
        await harness.Rules.RegisterAsync(Discount("7", version: 3));

        // Act
        var table = await harness.Rules.GetEffectiveAsync("Discount 2026.Q4");

        // Assert
        Assert.Equal(3, table.Version);
    }

    [Fact]
    public async Task GetEffective_TenantVersionWinsOverBase()
    {
        // Arrange
        var harness = new Harness();
        await harness.Rules.RegisterAsync(Discount("5", version: 2));
        await harness.Rules.RegisterAsync(Discount("10", version: 1, tenantId: TenantA.ToString()));

        // Act
        var table = await harness.Rules.GetEffectiveAsync("Discount 2026.Q4", TenantA);

        // Assert
        Assert.Equal(1, table.Version);
        Assert.Equal("10", table.Rules[0].Outputs[0].Value);
    }

    [Fact]
    public async Task GetEffective_TenantWithoutTenantVersionsFallsBackToBase()
    {
        // Arrange
        var harness = new Harness();
        await harness.Rules.RegisterAsync(Discount("5", version: 4));

        // Act
        var table = await harness.Rules.GetEffectiveAsync("Discount 2026.Q4", TenantA);

        // Assert
        Assert.Equal(4, table.Version);
        Assert.Null(table.TenantId);
    }

    [Fact]
    public async Task GetEffective_OnlyDraftVersions_Refused()
    {
        // Arrange
        var harness = new Harness();
        await harness.Rules.RegisterAsync(Discount("5", isPublished: false));

        // Act
        var exception = await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Rules.GetEffectiveAsync("Discount 2026.Q4"));

        // Assert
        Assert.Contains("Discount 2026.Q4", exception.Message);
    }

    [Fact]
    public async Task GetEffective_UnknownCode_Refused()
    {
        // Arrange
        var harness = new Harness();

        // Act
        var exception = await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Rules.GetEffectiveAsync("Missing"));

        // Assert
        Assert.Contains("Missing", exception.Message);
    }

    [Fact]
    public async Task GetEffective_FreshContextReadsTheStoredDocument()
    {
        // Arrange
        var harness = new Harness();
        await harness.Rules.RegisterAsync(SetupMatrix());

        // Act
        var table = await harness.FreshRules().GetEffectiveAsync("Manufacturing Setup Matrix");

        // Assert
        Assert.Equal(2, table.Inputs.Count);
        Assert.Equal(DecisionValueType.Number, table.Inputs[1].Type);
        Assert.True(table.Inputs[1].Required);
        Assert.Equal(DecisionHitPolicy.First, table.HitPolicy);
        Assert.Equal(4, table.Rules.Count);
        Assert.Equal(new[] { "shaft", "gear" }, table.Rules[2].Conditions[0].Set);
    }

    // Evaluation through the stored documents.

    [Fact]
    public async Task Evaluate_PilotSetupMatrix_HousingSmallBatch()
    {
        // Arrange
        var harness = new Harness();
        await harness.Rules.RegisterAsync(SetupMatrix());
        var instance = Instance("""{"partFamily":"housing","orderQuantity":42}""");

        // Act
        var decision = await harness.Rules.EvaluateAsync("Manufacturing Setup Matrix", instance);

        // Assert
        Assert.True(decision.Matched);
        Assert.Equal("30", decision.Outputs["setupMinutes"]);
        Assert.Equal("A", decision.Outputs["line"]);
        // The catch-all row matches too; the First hit policy takes the
        // housing row for the outputs.
        Assert.Equal(2, decision.MatchedRuleCount);
        Assert.Equal(
            "setupMinutes 30: partFamily = housing, 1 <= orderQuantity <= 99, "
                + "from table 'Manufacturing Setup Matrix'",
            decision.Why);
    }

    [Fact]
    public async Task Evaluate_PilotSetupMatrix_HousingLargeBatch()
    {
        // Arrange
        var harness = new Harness();
        await harness.Rules.RegisterAsync(SetupMatrix());
        var instance = Instance("""{"partFamily":"housing","orderQuantity":100}""");

        // Act
        var decision = await harness.Rules.EvaluateAsync("Manufacturing Setup Matrix", instance);

        // Assert
        Assert.True(decision.Matched);
        Assert.Equal("45", decision.Outputs["setupMinutes"]);
    }

    [Fact]
    public async Task Evaluate_PilotSetupMatrix_RotationalFamilies()
    {
        // Arrange
        var harness = new Harness();
        await harness.Rules.RegisterAsync(SetupMatrix());
        var instance = Instance("""{"partFamily":"shaft","orderQuantity":10}""");

        // Act
        var decision = await harness.Rules.EvaluateAsync("Manufacturing Setup Matrix", instance);

        // Assert
        Assert.True(decision.Matched);
        Assert.Equal("20", decision.Outputs["setupMinutes"]);
        Assert.Equal("B", decision.Outputs["line"]);
    }

    [Fact]
    public async Task Evaluate_PilotSetupMatrix_CatchAllRow()
    {
        // Arrange
        var harness = new Harness();
        await harness.Rules.RegisterAsync(SetupMatrix());
        var instance = Instance("""{"partFamily":"bracket","orderQuantity":10}""");

        // Act
        var decision = await harness.Rules.EvaluateAsync("Manufacturing Setup Matrix", instance);

        // Assert
        Assert.True(decision.Matched);
        Assert.Equal("15", decision.Outputs["setupMinutes"]);
        Assert.Equal("C", decision.Outputs["line"]);
    }

    [Fact]
    public async Task Evaluate_PilotScrapAllowance_CollectSum()
    {
        // Arrange
        var harness = new Harness();
        await harness.Rules.RegisterAsync(ScrapAllowance());
        var instance = Instance("""{"material":"steel"}""");

        // Act
        var decision = await harness.Rules.EvaluateAsync("Scrap Allowance", instance);

        // Assert
        Assert.True(decision.Matched);
        Assert.Equal("3", decision.Outputs["scrapPercent"]);
        Assert.Equal(2, decision.MatchedRuleCount);
        Assert.Equal(2, decision.Explanations.Count);
    }

    [Fact]
    public async Task Evaluate_TenantOverlayAppliesAtEvaluation()
    {
        // Arrange
        var harness = new Harness();
        await harness.Rules.RegisterAsync(Discount("5"));
        await harness.Rules.RegisterAsync(Discount("10", tenantId: TenantA.ToString()));
        var instance = Instance("""{"tier":"B"}""");

        // Act
        var baseDecision = await harness.Rules.EvaluateAsync("Discount 2026.Q4", instance);
        var tenantDecision = await harness.Rules.EvaluateAsync("Discount 2026.Q4", instance, TenantA);

        // Assert
        Assert.Equal("5", baseDecision.Outputs["discount"]);
        Assert.Equal("10", tenantDecision.Outputs["discount"]);
    }

    [Fact]
    public async Task Evaluate_RequiredInputMissing_FailsClosed()
    {
        // Arrange
        var harness = new Harness();
        await harness.Rules.RegisterAsync(SetupMatrix());
        var instance = Instance("""{"partFamily":"housing"}""");

        // Act
        var decision = await harness.Rules.EvaluateAsync("Manufacturing Setup Matrix", instance);

        // Assert
        Assert.False(decision.Matched);
        Assert.Empty(decision.Outputs);
        Assert.Contains("required input 'orderQuantity'", decision.Why);
    }

    [Fact]
    public async Task Evaluate_NoRuleMatched()
    {
        // Arrange
        var harness = new Harness();
        await harness.Rules.RegisterAsync(Discount("5"));
        var instance = Instance("""{"tier":"Z"}""");

        // Act
        var decision = await harness.Rules.EvaluateAsync("Discount 2026.Q4", instance);

        // Assert
        Assert.False(decision.Matched);
        Assert.Contains("no rule matched", decision.Why);
    }

    [Fact]
    public async Task Evaluate_UnknownCode_Refused()
    {
        // Arrange
        var harness = new Harness();
        var instance = Instance("""{"tier":"B"}""");

        // Act
        var exception = await Assert.ThrowsAsync<KeyNotFoundException>(
            () => harness.Rules.EvaluateAsync("Missing", instance));

        // Assert
        Assert.Contains("Missing", exception.Message);
    }
}
