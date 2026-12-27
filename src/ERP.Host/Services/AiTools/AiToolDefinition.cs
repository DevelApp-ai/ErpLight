using System.Text.Json.Nodes;
using ERP.Host.Services;

namespace ERP.Host.Services.AiTools;

/// <summary>
/// The HITL risk tier of one AI tool (TDS v3.0 section 9.2, milestone
/// M24 part 4): tier 1 is read-only decision support and executes;
/// tiers 2 and 3 (consequential, regulatory or money-adjacent) stay
/// fail-closed until a human-approval workflow is registered for the
/// tool, so nothing above tier 1 executes without a human in the
/// loop (GDPR Art. 22 posture: the outputs are decision support).
/// </summary>
public enum AiToolRiskTier
{
    /// <summary>Read-only decision support; executes directly.</summary>
    Tier1 = 1,

    /// <summary>Consequential; requires a registered human-approval workflow.</summary>
    Tier2 = 2,

    /// <summary>Regulatory or money-adjacent; requires a registered human-approval workflow.</summary>
    Tier3 = 3
}

/// <summary>
/// One tool of the AI tool surface (TDS v3.0 sections 9.1 to 9.3,
/// milestone M24 part 4): a named capability of one module, exposed
/// to callers through its workflow and guarded by three contracts at
/// once: the module's per-plugin authorization policy (M9, the caller
/// must hold Plugin-{module}), the JSON Schema draft 2020-12 input
/// contract (M15 SchemaValidator, server-side re-validation) and the
/// HITL risk tier. There are no generic write tools: every tool names
/// exactly the workflow it dispatches to.
/// </summary>
/// <param name="Module">The module id of the owning plugin, e.g. "KnowledgeActivation".</param>
/// <param name="ToolName">The stable tool name, the key of the invoke endpoint.</param>
/// <param name="Description">The one-line description callers see in the tool list.</param>
/// <param name="InputSchema">The draft 2020-12 input schema validated server-side on every invoke.</param>
/// <param name="WorkflowDefinitionId">The Elsa workflow the tool dispatches to.</param>
/// <param name="RiskTier">The HITL risk tier gating the execution.</param>
public sealed record AiToolDefinition(
    string Module,
    string ToolName,
    string Description,
    JsonObject InputSchema,
    string WorkflowDefinitionId,
    AiToolRiskTier RiskTier)
{
    /// <summary>
    /// The per-plugin authorization policy a caller must hold to see or
    /// invoke this tool (M9: Plugin-{module}, authenticated user).
    /// </summary>
    public string PolicyName => PluginApiMapper.PolicyName(Module);
}
