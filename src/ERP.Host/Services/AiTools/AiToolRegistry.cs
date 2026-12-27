using System.Text.Json.Nodes;
using ERP.Host.Services.Workflows;

namespace ERP.Host.Services.AiTools;

/// <summary>
/// The AI tool registry (TDS v3.0 sections 9.1 to 9.3, milestone M24
/// part 4): the code-owned catalogue of the exposed AI tools. The
/// registry is deterministic and instance-scoped by design: the
/// default registry is the shipped tool surface, and the SBOB-lineage
/// profile generator renders exactly this catalogue, so the committed
/// artifact and the runtime surface cannot drift silently (the drift
/// gate unit test regenerates and compares).
/// </summary>
public sealed class AiToolRegistry
{
    /// <summary>The tool name of the knowledge question answering tool.</summary>
    public const string KnowledgeAnswerToolName = "knowledge-answer";

    private readonly List<AiToolDefinition> _tools;

    /// <summary>
    /// Creates a registry over the given tools; the default surface is
    /// <see cref="CreateDefault"/>.
    /// </summary>
    public AiToolRegistry(IEnumerable<AiToolDefinition> tools)
    {
        _tools = (tools ?? throw new ArgumentNullException(nameof(tools))).ToList();
    }

    /// <summary>The shipped tool surface: the knowledge Q&amp;A tool, tier 1.</summary>
    public static AiToolRegistry CreateDefault()
        => new(new[] { KnowledgeAnswerTool() });

    /// <summary>
    /// The knowledge question answering tool: one question, up to ten
    /// cosine hits, one cited answer through the knowledge workflow.
    /// Read-only decision support, tier 1.
    /// </summary>
    public static AiToolDefinition KnowledgeAnswerTool()
        => new(
            "KnowledgeActivation",
            KnowledgeAnswerToolName,
            "Answers one question from the tenant's knowledge corpus with numbered citations (read-only decision support).",
            KnowledgeAnswerInputSchema(),
            KnowledgeWorkflowBuilder.DefinitionId,
            AiToolRiskTier.Tier1);

    /// <summary>
    /// The draft 2020-12 input schema of the knowledge Q&amp;A tool: a
    /// required non-blank question and an optional chunk budget clamped
    /// to one to ten. Strict: unknown properties are rejected.
    /// </summary>
    public static JsonObject KnowledgeAnswerInputSchema()
        => new()
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["question"] = new JsonObject
                {
                    ["type"] = "string",
                    ["minLength"] = 1
                },
                ["maxChunks"] = new JsonObject
                {
                    ["type"] = "integer",
                    ["minimum"] = 1,
                    ["maximum"] = 10,
                    ["default"] = 5
                }
            },
            ["required"] = new JsonArray("question"),
            ["additionalProperties"] = false
        };

    /// <summary>Every registered tool, in registry order.</summary>
    public IReadOnlyList<AiToolDefinition> Tools => _tools;

    /// <summary>Finds one tool by its exact name; null when unknown.</summary>
    public AiToolDefinition? Find(string toolName)
        => _tools.FirstOrDefault(tool =>
            string.Equals(tool.ToolName, toolName, StringComparison.Ordinal));
}
