using System.Text.Json.Nodes;
using ERP.Host.Services.AiTools;
using ERP.SchemaRegistry;

namespace ERP.Host.Tests.Services;

/// <summary>
/// M24 part 4 tests (TDS v3.0 sections 9.1 to 9.3): the AI tool
/// registry, the code-owned catalogue of the exposed tools. The
/// knowledge Q&amp;A tool is tier 1, dispatches to the knowledge
/// workflow, sits behind the module's plugin policy, and carries a
/// strict draft 2020-12 input contract the M15 validator enforces
/// server-side on every invoke.
/// </summary>
public class AiToolRegistryTests
{
    [Fact]
    public void DefaultRegistry_ExposesTheKnowledgeAnswerTool()
    {
        // Arrange
        var registry = AiToolRegistry.CreateDefault();

        // Act
        var tool = registry.Find(AiToolRegistry.KnowledgeAnswerToolName);

        // Assert: one tier 1 tool, behind the KnowledgeActivation plugin
        // policy, dispatching to the knowledge answer workflow.
        Assert.NotNull(tool);
        Assert.Single(registry.Tools);
        Assert.Equal("KnowledgeActivation", tool!.Module);
        Assert.Equal(AiToolRiskTier.Tier1, tool.RiskTier);
        Assert.Equal("Plugin-KnowledgeActivation", tool.PolicyName);
        Assert.Equal("knowledge-answer", tool.WorkflowDefinitionId);
        Assert.False(string.IsNullOrWhiteSpace(tool.Description));
    }

    [Fact]
    public void Find_UnknownTool_ReturnsNull()
    {
        // Arrange
        var registry = AiToolRegistry.CreateDefault();

        // Act
        var tool = registry.Find("not-a-tool");

        // Assert: unknown tools fail closed at lookup.
        Assert.Null(tool);
    }

    [Fact]
    public void InputSchema_AcceptsAValidQuestion()
    {
        // Arrange
        var schema = AiToolRegistry.KnowledgeAnswerInputSchema();
        var input = JsonNode.Parse("""{"question":"What is the notice period?"}""")!;

        // Act
        var outcome = SchemaValidator.Compile(schema).Validate(input);

        // Assert
        Assert.True(outcome.IsValid);
    }

    [Fact]
    public void InputSchema_AcceptsAChunkBudgetWithinRange()
    {
        // Arrange
        var schema = AiToolRegistry.KnowledgeAnswerInputSchema();
        var input = JsonNode.Parse("""{"question":"What is the notice period?","maxChunks":7}""")!;

        // Act
        var outcome = SchemaValidator.Compile(schema).Validate(input);

        // Assert
        Assert.True(outcome.IsValid);
    }

    [Theory]
    [InlineData("""{"maxChunks":5}""", "required")]
    [InlineData("""{"question":""}""", "minLength")]
    [InlineData("""{"question":"?","maxChunks":0}""", "minimum")]
    [InlineData("""{"question":"?","maxChunks":11}""", "maximum")]
    [InlineData("""{"question":"?","surprise":true}""", "additionalProperties")]
    [InlineData("""{"question":42}""", "type")]
    public void InputSchema_RejectsContractViolations(string body, string expectedKeyword)
    {
        // Arrange
        var schema = AiToolRegistry.KnowledgeAnswerInputSchema();
        var input = JsonNode.Parse(body)!;

        // Act
        var outcome = SchemaValidator.Compile(schema).Validate(input);

        // Assert: every violation names its draft 2020-12 keyword, so
        // the caller can fix the input.
        Assert.False(outcome.IsValid);
        Assert.Contains(outcome.Issues, issue => issue.Keyword == expectedKeyword);
    }
}
