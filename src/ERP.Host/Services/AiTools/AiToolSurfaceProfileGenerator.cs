using System.Text.Json;
using System.Text.Json.Nodes;

namespace ERP.Host.Services.AiTools;

/// <summary>
/// The SBOB-lineage tool-surface profile generator (TDS v3.0 sections
/// 9.1 to 9.3, milestone M24 part 4): renders the tool registry as a
/// deterministic JSON profile, the downstream Software-Bill-of-
/// Behavior input that documents which AI tools this build exposes,
/// under which policy and risk tier, and with which input contract.
/// Deterministic by construction: registry order, stable property
/// order, no timestamps, so the committed artifact and the drift gate
/// unit test regenerate the profile byte-stably from the registry.
/// </summary>
public static class AiToolSurfaceProfileGenerator
{
    /// <summary>The profile type identifier.</summary>
    public const string ProfileType = "erplight-ai-tool-surface";

    /// <summary>The profile format version.</summary>
    public const string ProfileVersion = "0.1.0";

    /// <summary>
    /// Generates the tool-surface profile for one registry.
    /// </summary>
    /// <param name="registry">The tool registry to render.</param>
    /// <returns>The indented profile JSON document.</returns>
    public static string Generate(AiToolRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        var tools = new JsonArray();
        foreach (var tool in registry.Tools)
        {
            tools.Add(new JsonObject
            {
                ["module"] = tool.Module,
                ["tool"] = tool.ToolName,
                ["description"] = tool.Description,
                ["riskTier"] = (int)tool.RiskTier,
                ["workflowDefinitionId"] = tool.WorkflowDefinitionId,
                ["policyName"] = tool.PolicyName,
                ["inputSchema"] = tool.InputSchema.DeepClone()
            });
        }

        var profile = new JsonObject
        {
            ["profile"] = ProfileType,
            ["schemaVersion"] = ProfileVersion,
            ["generatedFrom"] = "AiToolRegistry",
            ["tools"] = tools
        };

        return profile.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}
