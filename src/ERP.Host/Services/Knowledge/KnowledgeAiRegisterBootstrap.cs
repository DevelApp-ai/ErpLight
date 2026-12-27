using System.Text.Json;
using ERP.Host.Services.Compliance;

namespace ERP.Host.Services.Knowledge;

/// <summary>
/// The AI register bootstrap of the knowledge assistant (TDS v3.0
/// section 10.4, milestone M24 part 4): while the knowledge surface is
/// enabled, the assistant capability is recorded in the M18 AI
/// register as a transparency-tier capability, with the HITL posture
/// (GDPR Art. 22: the outputs are decision support, no automated
/// decision) as the evaluation record. Idempotent: a capability that
/// is already registered is left alone, so restarts do not trip the
/// register's duplicate guard.
/// </summary>
public static class KnowledgeAiRegisterBootstrap
{
    /// <summary>The registered capability name of the knowledge assistant.</summary>
    public const string Capability = "knowledge-activation.answer-assistant";

    /// <summary>
    /// Registers the knowledge assistant capability when it is not on
    /// the register yet. Call inside a scope; the register is scoped.
    /// </summary>
    public static async Task RegisterAssistantAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        var register = services.GetRequiredService<IAiRegisterService>();
        var existing = await register.ListAsync(tenantId: null, cancellationToken);
        if (existing.Any(row => string.Equals(row.Capability, Capability, StringComparison.Ordinal)))
        {
            // Idempotent: the register is the ledger, restarts do not
            // re-register.
            return;
        }

        var evaluation = JsonSerializer.Serialize(new
        {
            capability = Capability,
            tier = "transparency",
            humanInTheLoop = "tier 1 executes read-only question answering with citations; tiers 2 and 3 stay fail-closed behind a registered human-approval workflow",
            gdprArticle22 = "GDPR Art. 22: outputs are decision support for a human; no automated decision-making",
            grounding = "answers synthesize only from cited retrieval over the tenant knowledge corpus",
            transparencyArtifact = "docs/M24-Knowledge-Activation.md"
        });

        await register.RegisterCapabilityAsync(
            Capability,
            "transparency",
            transparencyArtifactRef: "docs/M24-Knowledge-Activation.md",
            evaluationRecordJson: evaluation,
            tenantId: null,
            cancellationToken);
    }
}
