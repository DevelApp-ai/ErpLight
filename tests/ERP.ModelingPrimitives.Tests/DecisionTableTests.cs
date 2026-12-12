using System.Text.Json.Nodes;

namespace ERP.ModelingPrimitives.Tests;

/// <summary>Tests for the decision-table engine (TDS v3.0 section 6.7, milestone M17).</summary>
public sealed class DecisionTableTests
{
    private static DecisionTable DiscountTable()
    {
        return new DecisionTable(
            Code: "Discount 2026.Q4",
            Inputs: new[]
            {
                new DecisionInput("tier", DecisionValueType.String, Required: true),
                new DecisionInput("orderTotal", DecisionValueType.Number, Required: true),
            },
            Outputs: new[] { "discount", "creditBlock" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("tier", DecisionMatchKind.Equals, Value: "B"),
                        new DecisionCondition("orderTotal", DecisionMatchKind.GreaterOrEqual, Value: "10000"),
                    },
                    Outputs: new[]
                    {
                        new DecisionOutputCell("discount", "5%"),
                        new DecisionOutputCell("creditBlock", "no"),
                    },
                    Id: "tier-b-10k"),
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("tier", DecisionMatchKind.Equals, Value: "A"),
                        new DecisionCondition("orderTotal", DecisionMatchKind.GreaterOrEqual, Value: "10000"),
                    },
                    Outputs: new[]
                    {
                        new DecisionOutputCell("discount", "8%"),
                        new DecisionOutputCell("creditBlock", "no"),
                    },
                    Id: "tier-a-10k"),
            });
    }

    [Fact]
    public void Validate_RejectsEmptyCode()
    {
        // Arrange
        var table = new DecisionTable(
            Code: " ",
            Inputs: new[] { new DecisionInput("a") },
            Outputs: new[] { "out" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new DecisionCondition[0],
                    Outputs: new[] { new DecisionOutputCell("out", "x") }),
            });

        // Act
        var issues = table.Validate();

        // Assert
        Assert.Contains("table code must be non-empty", issues);
    }

    [Fact]
    public void Validate_RejectsDuplicateInputsAndOutputs()
    {
        // Arrange
        var table = new DecisionTable(
            Code: "dup",
            Inputs: new[] { new DecisionInput("a"), new DecisionInput("a") },
            Outputs: new[] { "out", "out" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("a", DecisionMatchKind.Equals, Value: "x"),
                    },
                    Outputs: new[] { new DecisionOutputCell("out", "x") }),
            });

        // Act
        var issues = table.Validate();

        // Assert
        Assert.Contains(issues, issue => issue.Contains("duplicate input 'a'"));
        Assert.Contains(issues, issue => issue.Contains("duplicate output 'out'"));
    }

    [Fact]
    public void Validate_RejectsUndeclaredInputAndOutputInRules()
    {
        // Arrange
        var table = new DecisionTable(
            Code: "undeclared",
            Inputs: new[] { new DecisionInput("a") },
            Outputs: new[] { "out" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("b", DecisionMatchKind.Equals, Value: "x"),
                    },
                    Outputs: new[] { new DecisionOutputCell("elsewhere", "x") }),
            });

        // Act
        var issues = table.Validate();

        // Assert
        Assert.Contains(issues, issue => issue.Contains("undeclared input 'b'"));
        Assert.Contains(issues, issue => issue.Contains("undeclared output 'elsewhere'"));
    }

    [Fact]
    public void Validate_RejectsRangeConditionOnStringInput()
    {
        // Arrange
        var table = new DecisionTable(
            Code: "range-string",
            Inputs: new[] { new DecisionInput("name") },
            Outputs: new[] { "out" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("name", DecisionMatchKind.Between, Min: "a", Max: "z"),
                    },
                    Outputs: new[] { new DecisionOutputCell("out", "x") }),
            });

        // Act
        var issues = table.Validate();

        // Assert
        Assert.Contains(issues, issue => issue.Contains("Between needs a Number or Date input"));
    }

    [Fact]
    public void Validate_RejectsInvertedRange()
    {
        // Arrange
        var table = new DecisionTable(
            Code: "inverted",
            Inputs: new[] { new DecisionInput("amount", DecisionValueType.Number) },
            Outputs: new[] { "out" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("amount", DecisionMatchKind.Between, Min: "100", Max: "10"),
                    },
                    Outputs: new[] { new DecisionOutputCell("out", "x") }),
            });

        // Act
        var issues = table.Validate();

        // Assert
        Assert.Contains(issues, issue => issue.Contains("min greater than max"));
    }

    [Fact]
    public void Validate_RejectsUnparseableOperandForInputType()
    {
        // Arrange: a Number input with a non-numeric operand.
        var table = new DecisionTable(
            Code: "bad-operand",
            Inputs: new[] { new DecisionInput("amount", DecisionValueType.Number) },
            Outputs: new[] { "out" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("amount", DecisionMatchKind.Equals, Value: "many"),
                    },
                    Outputs: new[] { new DecisionOutputCell("out", "x") }),
            });

        // Act
        var issues = table.Validate();

        // Assert
        Assert.Contains(issues, issue => issue.Contains("is not a valid Number for 'amount'"));
    }

    [Fact]
    public void Validate_RejectsDuplicatePrioritiesUnderPriorityPolicy()
    {
        // Arrange
        var table = new DecisionTable(
            Code: "prio",
            Inputs: new[] { new DecisionInput("a") },
            Outputs: new[] { "out" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new DecisionCondition[0],
                    Outputs: new[] { new DecisionOutputCell("out", "1") },
                    Priority: 5),
                new DecisionRule(
                    Conditions: new DecisionCondition[0],
                    Outputs: new[] { new DecisionOutputCell("out", "2") },
                    Priority: 5),
            },
            HitPolicy: DecisionHitPolicy.Priority);

        // Act
        var issues = table.Validate();

        // Assert
        Assert.Contains(issues, issue => issue.Contains("requires unique priorities"));
    }

    [Fact]
    public void Validate_RejectsAggregationOutsideCollectPolicy()
    {
        // Arrange
        var table = new DecisionTable(
            Code: "agg-first",
            Inputs: new[] { new DecisionInput("a") },
            Outputs: new[] { "out" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new DecisionCondition[0],
                    Outputs: new[] { new DecisionOutputCell("out", "1") }),
            },
            HitPolicy: DecisionHitPolicy.First,
            Aggregation: DecisionAggregation.Sum);

        // Act
        var issues = table.Validate();

        // Assert
        Assert.Contains(issues, issue => issue.Contains("only applies to the Collect hit policy"));
    }

    [Fact]
    public void Validate_RejectsNonNumericOutputUnderSumAggregation()
    {
        // Arrange: Sum aggregation demands every rule set every output numerically.
        var table = new DecisionTable(
            Code: "sum-bad",
            Inputs: new[] { new DecisionInput("a") },
            Outputs: new[] { "score" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new DecisionCondition[0],
                    Outputs: new[] { new DecisionOutputCell("score", "high") }),
            },
            HitPolicy: DecisionHitPolicy.Collect,
            Aggregation: DecisionAggregation.Sum);

        // Act
        var issues = table.Validate();

        // Assert
        Assert.Contains(issues, issue => issue.Contains("is not a number for Sum aggregation"));
    }

    [Fact]
    public void Validate_RejectsIdenticalConditionsUnderUniquePolicy()
    {
        // Arrange
        var table = new DecisionTable(
            Code: "unique-dup",
            Inputs: new[] { new DecisionInput("a") },
            Outputs: new[] { "out" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("a", DecisionMatchKind.Equals, Value: "x"),
                    },
                    Outputs: new[] { new DecisionOutputCell("out", "1") }),
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("a", DecisionMatchKind.Equals, Value: "x"),
                    },
                    Outputs: new[] { new DecisionOutputCell("out", "2") }),
            },
            HitPolicy: DecisionHitPolicy.Unique);

        // Act
        var issues = table.Validate();

        // Assert
        Assert.Contains(issues, issue => issue.Contains("cannot have two rules with identical conditions"));
    }

    [Fact]
    public void EnsureValid_ThrowsWithAllIssues()
    {
        // Arrange: both an empty code and a duplicate input.
        var table = new DecisionTable(
            Code: "",
            Inputs: new[] { new DecisionInput("a"), new DecisionInput("a") },
            Outputs: new[] { "out" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new DecisionCondition[0],
                    Outputs: new[] { new DecisionOutputCell("out", "x") }),
            });

        // Act & Assert
        var ex = Assert.Throws<ArgumentException>(table.EnsureValid);
        Assert.Contains("table code must be non-empty", ex.Message);
        Assert.Contains("duplicate input 'a'", ex.Message);
    }

    [Fact]
    public void Constructor_RejectsNullTable()
    {
        // Act & Assert
        Assert.Throws<ArgumentNullException>(() => new DecisionTableEvaluator(null!));
    }

    [Fact]
    public void Evaluate_FirstPolicy_PicksTheMatchingRow()
    {
        // Arrange
        var evaluator = new DecisionTableEvaluator(DiscountTable());

        // Act: tier B over 10K matches the tier-b-10k row.
        var result = evaluator.Evaluate(new JsonObject { ["tier"] = "B", ["orderTotal"] = 12000 });

        // Assert
        Assert.True(result.Matched);
        Assert.Equal("5%", result.Outputs["discount"]);
        Assert.Equal("no", result.Outputs["creditBlock"]);
    }

    [Fact]
    public void Evaluate_WhyPanelMatchesTheTdsShape()
    {
        // Arrange
        var evaluator = new DecisionTableEvaluator(DiscountTable());

        // Act
        var result = evaluator.Evaluate(new JsonObject { ["tier"] = "B", ["orderTotal"] = 12000 });

        // Assert: the TDS shape is "discount 5%: tier B, order > 10K,
        // from table 'Discount 2026.Q4'".
        Assert.Equal(
            "discount 5%: tier = B, orderTotal >= 10000, from table 'Discount 2026.Q4'",
            result.Why);
    }

    [Fact]
    public void Evaluate_NoMatch_ReportsWhy()
    {
        // Arrange
        var evaluator = new DecisionTableEvaluator(DiscountTable());

        // Act: tier C matches no rule.
        var result = evaluator.Evaluate(new JsonObject { ["tier"] = "C", ["orderTotal"] = 12000 });

        // Assert
        Assert.False(result.Matched);
        Assert.Equal("no rule matched in table 'Discount 2026.Q4'", result.Why);
        Assert.Empty(result.Outputs);
    }

    [Fact]
    public void Evaluate_RequiredInputMissing_GatesTheEvaluation()
    {
        // Arrange
        var evaluator = new DecisionTableEvaluator(DiscountTable());

        // Act: tier is required but blank.
        var result = evaluator.Evaluate(new JsonObject { ["orderTotal"] = 12000 });

        // Assert
        Assert.False(result.Matched);
        Assert.Contains("required input 'tier' is missing", result.Why);
    }

    [Fact]
    public void Evaluate_NumberCoercedFromStringProperty()
    {
        // Arrange
        var evaluator = new DecisionTableEvaluator(DiscountTable());

        // Act: the total arrives as a JSON string, registry-style.
        var result = evaluator.Evaluate(new JsonObject { ["tier"] = "B", ["orderTotal"] = "12000" });

        // Assert
        Assert.True(result.Matched);
        Assert.Equal("5%", result.Outputs["discount"]);
    }

    [Fact]
    public void Evaluate_UnparseableNumberDoesNotMatch()
    {
        // Arrange: a table whose Number input is optional.
        var table = new DecisionTable(
            Code: "unparseable",
            Inputs: new[] { new DecisionInput("amount", DecisionValueType.Number) },
            Outputs: new[] { "band" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("amount", DecisionMatchKind.GreaterOrEqual, Value: "10000"),
                    },
                    Outputs: new[] { new DecisionOutputCell("band", "big") },
                    Id: "big"),
            });

        // Act: a non-numeric value is blank, so the bound does not match.
        var result = new DecisionTableEvaluator(table).Evaluate(new JsonObject { ["amount"] = "plenty" });

        // Assert
        Assert.False(result.Matched);
        Assert.Equal("no rule matched in table 'unparseable'", result.Why);
    }

    [Fact]
    public void Evaluate_UnparseableRequiredNumber_GatesAsMissing()
    {
        // Arrange: the required Number input receives a non-numeric value.
        var table = new DecisionTable(
            Code: "unparseable-required",
            Inputs: new[]
            {
                new DecisionInput("amount", DecisionValueType.Number, Required: true),
            },
            Outputs: new[] { "band" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("amount", DecisionMatchKind.GreaterOrEqual, Value: "10000"),
                    },
                    Outputs: new[] { new DecisionOutputCell("band", "big") },
                    Id: "big"),
            });

        // Act
        var result = new DecisionTableEvaluator(table).Evaluate(new JsonObject { ["amount"] = "plenty" });

        // Assert: an unparseable required number is blank, so the
        // required gate reports it as missing.
        Assert.False(result.Matched);
        Assert.Equal(
            "required input 'amount' is missing, from table 'unparseable-required'",
            result.Why);
    }

    [Fact]
    public void Evaluate_ExplanationsCarryRuleIdAndConditions()
    {
        // Arrange
        var evaluator = new DecisionTableEvaluator(DiscountTable());

        // Act
        var result = evaluator.Evaluate(new JsonObject { ["tier"] = "B", ["orderTotal"] = 12000 });

        // Assert
        var explanation = Assert.Single(result.Explanations);
        Assert.Equal("tier-b-10k", explanation.Rule);
        Assert.Equal(new[] { "tier = B", "orderTotal >= 10000" }, explanation.Conditions);
        Assert.Equal("5%", explanation.Outputs["discount"]);
    }

    [Fact]
    public void Evaluate_DefaultRuleIdIsTheRowNumber()
    {
        // Arrange: a rule without an id.
        var table = new DecisionTable(
            Code: "anon",
            Inputs: new[] { new DecisionInput("a") },
            Outputs: new[] { "out" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("a", DecisionMatchKind.Equals, Value: "x"),
                    },
                    Outputs: new[] { new DecisionOutputCell("out", "v") }),
            });

        // Act
        var result = new DecisionTableEvaluator(table).Evaluate(new JsonObject { ["a"] = "x" });

        // Assert
        Assert.Equal("row 1", Assert.Single(result.Explanations).Rule);
    }

    [Fact]
    public void Evaluate_UnsetOutputIsAbsentFromTheResult()
    {
        // Arrange: the rule leaves creditBlock unset.
        var table = new DecisionTable(
            Code: "partial",
            Inputs: new[] { new DecisionInput("a") },
            Outputs: new[] { "discount", "creditBlock" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("a", DecisionMatchKind.Equals, Value: "x"),
                    },
                    Outputs: new[] { new DecisionOutputCell("discount", "5%") }),
            });

        // Act
        var result = new DecisionTableEvaluator(table).Evaluate(new JsonObject { ["a"] = "x" });

        // Assert
        Assert.True(result.Matched);
        Assert.Equal("5%", result.Outputs["discount"]);
        Assert.False(result.Outputs.ContainsKey("creditBlock"));
    }

    [Fact]
    public void Evaluate_UniquePolicy_SingleMatchSucceeds()
    {
        // Arrange: the two rules have disjoint conditions.
        var table = new DecisionTable(
            Code: "credit",
            Inputs: new[] { new DecisionInput("amount", DecisionValueType.Number) },
            Outputs: new[] { "creditBlock" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("amount", DecisionMatchKind.GreaterOrEqual, Value: "50000"),
                    },
                    Outputs: new[] { new DecisionOutputCell("creditBlock", "yes") },
                    Id: "over-50k"),
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("amount", DecisionMatchKind.LessOrEqual, Value: "49999.99"),
                    },
                    Outputs: new[] { new DecisionOutputCell("creditBlock", "no") },
                    Id: "under-50k"),
            },
            HitPolicy: DecisionHitPolicy.Unique);

        // Act
        var result = new DecisionTableEvaluator(table).Evaluate(new JsonObject { ["amount"] = 60000 });

        // Assert
        Assert.True(result.Matched);
        Assert.Equal("yes", result.Outputs["creditBlock"]);
    }

    [Fact]
    public void Evaluate_UniquePolicy_ViolatedWhenTwoRulesMatch()
    {
        // Arrange: an amount that satisfies both disjoint-looking bounds
        // is impossible here, so use two inputs the instance satisfies
        // through two rules with an Any condition instead.
        var table = new DecisionTable(
            Code: "unique-any",
            Inputs: new[] { new DecisionInput("a") },
            Outputs: new[] { "out" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[] { new DecisionCondition("a", DecisionMatchKind.Any) },
                    Outputs: new[] { new DecisionOutputCell("out", "1") }),
                new DecisionRule(
                    Conditions: new[] { new DecisionCondition("a", DecisionMatchKind.NonBlank) },
                    Outputs: new[] { new DecisionOutputCell("out", "2") }),
            },
            HitPolicy: DecisionHitPolicy.Unique);

        // Act: both rules match.
        var result = new DecisionTableEvaluator(table).Evaluate(new JsonObject { ["a"] = "x" });

        // Assert
        Assert.False(result.Matched);
        Assert.Contains("unique hit policy violated: 2 rules matched", result.Why);
    }

    [Fact]
    public void Evaluate_PriorityPolicy_PicksTheLowestPriorityNumber()
    {
        // Arrange: the catch-all sits first but has a higher priority number.
        var table = new DecisionTable(
            Code: "prio",
            Inputs: new[] { new DecisionInput("amount", DecisionValueType.Number) },
            Outputs: new[] { "fee" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[] { new DecisionCondition("amount", DecisionMatchKind.Any) },
                    Outputs: new[] { new DecisionOutputCell("fee", "standard") },
                    Priority: 10,
                    Id: "catch-all"),
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("amount", DecisionMatchKind.GreaterOrEqual, Value: "10000"),
                    },
                    Outputs: new[] { new DecisionOutputCell("fee", "negotiated") },
                    Priority: 1,
                    Id: "big-order"),
            },
            HitPolicy: DecisionHitPolicy.Priority);

        // Act
        var result = new DecisionTableEvaluator(table).Evaluate(new JsonObject { ["amount"] = 20000 });

        // Assert: both rules matched, priority 1 won.
        Assert.True(result.Matched);
        Assert.Equal("negotiated", result.Outputs["fee"]);
        Assert.Equal(2, result.MatchedRuleCount);
        Assert.Equal("big-order", Assert.Single(result.Explanations).Rule);
    }

    [Fact]
    public void Evaluate_CollectSum_AggregatesNumericOutputs()
    {
        // Arrange: three volume bands all matching the same instance.
        var table = new DecisionTable(
            Code: "points",
            Inputs: new[] { new DecisionInput("amount", DecisionValueType.Number) },
            Outputs: new[] { "points" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("amount", DecisionMatchKind.GreaterOrEqual, Value: "1000"),
                    },
                    Outputs: new[] { new DecisionOutputCell("points", "10.5") },
                    Id: "over-1k"),
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("amount", DecisionMatchKind.GreaterOrEqual, Value: "500"),
                    },
                    Outputs: new[] { new DecisionOutputCell("points", "20.25") },
                    Id: "over-500"),
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("amount", DecisionMatchKind.NonBlank),
                    },
                    Outputs: new[] { new DecisionOutputCell("points", "5") },
                    Id: "any"),
            },
            HitPolicy: DecisionHitPolicy.Collect,
            Aggregation: DecisionAggregation.Sum);

        // Act
        var result = new DecisionTableEvaluator(table).Evaluate(new JsonObject { ["amount"] = 1500 });

        // Assert: invariantly formatted sum across the three matched rules.
        Assert.True(result.Matched);
        Assert.Equal("35.75", result.Outputs["points"]);
        Assert.Equal(3, result.MatchedRuleCount);
    }

    [Fact]
    public void Evaluate_CollectMinAndMax_PickTheAggregatedBound()
    {
        // Arrange
        var table = new DecisionTable(
            Code: "risk",
            Inputs: new[] { new DecisionInput("amount", DecisionValueType.Number) },
            Outputs: new[] { "risk" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("amount", DecisionMatchKind.GreaterOrEqual, Value: "1000"),
                    },
                    Outputs: new[] { new DecisionOutputCell("risk", "3") },
                    Id: "over-1k"),
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("amount", DecisionMatchKind.GreaterOrEqual, Value: "500"),
                    },
                    Outputs: new[] { new DecisionOutputCell("risk", "7") },
                    Id: "over-500"),
            },
            HitPolicy: DecisionHitPolicy.Collect,
            Aggregation: DecisionAggregation.Max);

        // Act
        var result = new DecisionTableEvaluator(table).Evaluate(new JsonObject { ["amount"] = 1500 });

        // Assert
        Assert.Equal("7", result.Outputs["risk"]);
        Assert.Contains("2 matched rules (Max)", result.Why);
    }

    [Fact]
    public void Evaluate_CollectCount_ReportsTheNumberOfMatches()
    {
        // Arrange
        var table = new DecisionTable(
            Code: "flags",
            Inputs: new[] { new DecisionInput("amount", DecisionValueType.Number) },
            Outputs: new[] { "flag" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("amount", DecisionMatchKind.GreaterOrEqual, Value: "1000"),
                    },
                    Outputs: new[] { new DecisionOutputCell("flag", "over-1k") },
                    Id: "over-1k"),
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("amount", DecisionMatchKind.NonBlank),
                    },
                    Outputs: new[] { new DecisionOutputCell("flag", "present") },
                    Id: "present"),
            },
            HitPolicy: DecisionHitPolicy.Collect,
            Aggregation: DecisionAggregation.Count);

        // Act
        var result = new DecisionTableEvaluator(table).Evaluate(new JsonObject { ["amount"] = 1500 });

        // Assert
        Assert.Equal("2", result.Outputs["count"]);
        Assert.Contains("count 2: 2 matched rules", result.Why);
    }

    [Fact]
    public void Evaluate_CollectWithoutAggregation_MergesInRuleOrder()
    {
        // Arrange
        var table = new DecisionTable(
            Code: "merge",
            Inputs: new[] { new DecisionInput("a") },
            Outputs: new[] { "out" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[] { new DecisionCondition("a", DecisionMatchKind.Any) },
                    Outputs: new[] { new DecisionOutputCell("out", "first") },
                    Id: "r1"),
                new DecisionRule(
                    Conditions: new[] { new DecisionCondition("a", DecisionMatchKind.NonBlank) },
                    Outputs: new[] { new DecisionOutputCell("out", "second") },
                    Id: "r2"),
            },
            HitPolicy: DecisionHitPolicy.Collect,
            Aggregation: DecisionAggregation.None);

        // Act
        var result = new DecisionTableEvaluator(table).Evaluate(new JsonObject { ["a"] = "x" });

        // Assert: both matched, the later rule won the merged output.
        Assert.Equal("second", result.Outputs["out"]);
        Assert.Equal(2, result.Explanations.Count);
    }

    [Fact]
    public void Evaluate_InSet_MatchesDeclaredMembers()
    {
        // Arrange
        var table = new DecisionTable(
            Code: "region",
            Inputs: new[] { new DecisionInput("country") },
            Outputs: new[] { "region" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition(
                            "country",
                            DecisionMatchKind.InSet,
                            Values: new[] { "dk", "se", "no" }),
                    },
                    Outputs: new[] { new DecisionOutputCell("region", "nordics") },
                    Id: "nordic"),
            });

        // Act
        var nordics = new DecisionTableEvaluator(table).Evaluate(new JsonObject { ["country"] = "dk" });
        var elsewhere = new DecisionTableEvaluator(table).Evaluate(new JsonObject { ["country"] = "de" });

        // Assert
        Assert.True(nordics.Matched);
        Assert.Equal("nordics", nordics.Outputs["region"]);
        Assert.False(elsewhere.Matched);
    }

    [Fact]
    public void Evaluate_Between_IsInclusiveOnBothBounds()
    {
        // Arrange
        var table = new DecisionTable(
            Code: "band",
            Inputs: new[] { new DecisionInput("amount", DecisionValueType.Number) },
            Outputs: new[] { "band" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition("amount", DecisionMatchKind.Between, Min: "100", Max: "200"),
                    },
                    Outputs: new[] { new DecisionOutputCell("band", "mid") },
                    Id: "mid"),
            });

        // Act
        var evaluator = new DecisionTableEvaluator(table);
        var lower = evaluator.Evaluate(new JsonObject { ["amount"] = 100 });
        var upper = evaluator.Evaluate(new JsonObject { ["amount"] = 200 });
        var outside = evaluator.Evaluate(new JsonObject { ["amount"] = 201 });

        // Assert
        Assert.True(lower.Matched);
        Assert.True(upper.Matched);
        Assert.False(outside.Matched);
    }

    [Fact]
    public void Evaluate_DateInputs_CompareInclusively()
    {
        // Arrange
        var table = new DecisionTable(
            Code: "quarter",
            Inputs: new[]
            {
                new DecisionInput("shipDate", DecisionValueType.Date),
                new DecisionInput("rush", DecisionValueType.Boolean),
            },
            Outputs: new[] { "lane" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[]
                    {
                        new DecisionCondition(
                            "shipDate",
                            DecisionMatchKind.Between,
                            Min: "2026-01-01",
                            Max: "2026-03-31"),
                        new DecisionCondition("rush", DecisionMatchKind.Equals, Value: "true"),
                    },
                    Outputs: new[] { new DecisionOutputCell("lane", "air") },
                    Id: "q1-rush"),
            });

        // Act: an ISO date string and a JSON boolean.
        var result = new DecisionTableEvaluator(table).Evaluate(
            new JsonObject { ["shipDate"] = "2026-02-01", ["rush"] = true });

        // Assert
        Assert.True(result.Matched);
        Assert.Equal("air", result.Outputs["lane"]);
    }

    [Fact]
    public void Evaluate_BlankAndNonBlankConditions()
    {
        // Arrange: one rule demands a blank input, another a set one.
        var table = new DecisionTable(
            Code: "carrier",
            Inputs: new[] { new DecisionInput("carrier") },
            Outputs: new[] { "action" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[] { new DecisionCondition("carrier", DecisionMatchKind.Blank) },
                    Outputs: new[] { new DecisionOutputCell("action", "assign") },
                    Id: "needs-carrier"),
                new DecisionRule(
                    Conditions: new[] { new DecisionCondition("carrier", DecisionMatchKind.NonBlank) },
                    Outputs: new[] { new DecisionOutputCell("action", "ship") },
                    Id: "has-carrier"),
            });

        // Act
        var evaluator = new DecisionTableEvaluator(table);
        var missing = evaluator.Evaluate(new JsonObject { ["other"] = 1 });
        var empty = evaluator.Evaluate(new JsonObject { ["carrier"] = "" });
        var present = evaluator.Evaluate(new JsonObject { ["carrier"] = "DHL" });

        // Assert: absent and empty are both blank; a set value is not.
        Assert.Equal("assign", missing.Outputs["action"]);
        Assert.Equal("assign", empty.Outputs["action"]);
        Assert.Equal("ship", present.Outputs["action"]);
    }

    [Fact]
    public void Evaluate_AnyMatchesWithMissingInput()
    {
        // Arrange: the catch-all needs no input value at all.
        var table = new DecisionTable(
            Code: "fallback",
            Inputs: new[] { new DecisionInput("a") },
            Outputs: new[] { "out" },
            Rules: new[]
            {
                new DecisionRule(
                    Conditions: new[] { new DecisionCondition("a", DecisionMatchKind.Any) },
                    Outputs: new[] { new DecisionOutputCell("out", "fallback") },
                    Id: "fallback"),
            });

        // Act: no instance at all.
        var result = new DecisionTableEvaluator(table).Evaluate(null);

        // Assert
        Assert.True(result.Matched);
        Assert.Equal("fallback", result.Outputs["out"]);
    }
}
