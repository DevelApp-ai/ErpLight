using ERP.Host.Services;
using ERP.Host.Services.Resilience;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Knowledge;

/// <summary>
/// The knowledge host wiring (TDS v3.0 sections 6.9 and 9.3, milestone
/// M24 part 4): one entry point called AFTER the plugin
/// ConfigureServices loop, so the host overlays win over the plugin's
/// defaults. It registers the host options, the OpenAI-compatible
/// synthesis client with external-call resilience (PRT-2, #53), the
/// plugin type resolver, and, when the Knowledge Activation plugin is
/// loaded, two overlays: the DispatchProxy synthesis bridge replaces
/// the plugin's deterministic extractive provider, and the plugin's
/// answer service is re-registered with the configured grounding
/// threshold. Strictly opt-in: Program.cs calls this only while
/// Knowledge:Enabled is true (org decision #111).
/// </summary>
public static class KnowledgeStartup
{
    /// <summary>
    /// Registers the host knowledge surface. Call after the plugin
    /// services are configured so the overlays land last.
    /// </summary>
    /// <param name="services">The host service collection.</param>
    /// <param name="options">The bound knowledge options.</param>
    /// <param name="plugins">The loaded plugin manager.</param>
    public static void ConfigureKnowledge(
        IServiceCollection services,
        KnowledgeOptions options,
        PluginManager plugins)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(plugins);

        services.AddSingleton(options);
        services.AddSingleton<IKnowledgePluginTypeResolver>(new LoadedKnowledgePluginTypeResolver(plugins));

        // The synthesis client (M22 PRT-2 pattern, #53): per-attempt
        // timeout + retry + circuit breaker per backend, one breaker
        // for the knowledge synthesis so a broken provider does not
        // trip the other external calls.
        services.AddHttpClient<OpenAiCompatibleSynthesisProvider>()
            .AddHttpMessageHandler(sp => new ResilienceHandler(
                ResiliencePolicies.CreateExternalCallPolicy(
                    "knowledge-synthesis",
                    logger: sp.GetRequiredService<ILogger<ResilienceHandler>>())));
        services.AddSingleton<IHostAnswerSynthesis>(sp =>
            sp.GetRequiredService<OpenAiCompatibleSynthesisProvider>());

        // The overlays only apply when the plugin surface is present:
        // without the plugin the flow fails closed at invocation.
        var types = new LoadedKnowledgePluginTypeResolver(plugins).Resolve();
        if (types is null)
        {
            return;
        }

        // Overlay 1: the host's synthesis providers replace the
        // plugin's deterministic extractive provider (the last
        // registration wins); the DispatchProxy bridge implements the
        // plugin interface without a compile-time reference.
        services.RemoveAll(types.SynthesisInterfaceType);
        services.AddSingleton(types.SynthesisInterfaceType, sp =>
            KnowledgeSynthesisProxy.Create(
                types.SynthesisInterfaceType,
                sp.GetRequiredService<IHostAnswerSynthesis>()));

        // Overlay 2: the plugin's answer service re-registers with the
        // configured grounding threshold (the plugin default is zero
        // because the deterministic CI embeddings are content-hash
        // based, not semantic).
        services.RemoveAll(types.AnswerServiceType);
        services.AddScoped(types.AnswerServiceType, sp =>
            ActivatorUtilities.CreateInstance(sp, types.AnswerServiceType, options.GroundingThreshold));

        // The host answer flow seam: the Elsa knowledge workflow and
        // the MCP tool surface answer through this facade only.
        services.AddScoped<IKnowledgeAnswerFlow, PluginKnowledgeAnswerFlow>();
    }
}
