namespace ERP.Host.Services.Knowledge;

/// <summary>
/// Knowledge Activation host settings (TDS v3.0 sections 6.9 and 9.3,
/// milestone M24 part 4): the host assistant surface is strictly
/// opt-in (org decision #111: temporary feature flags for incomplete
/// functionality, production default off), and the synthesis provider
/// presets follow the Legaldesk convention: the Mistral API
/// (EU-hosted service, EU data residency) or a local OpenAI-compatible
/// runtime (in-house), both over the OpenAI-compatible chat
/// completions shape. The grounding threshold configures the plugin's
/// answer service: below it the assistant answers "not grounded"
/// instead of guessing (TDS 9.3.4 answer-integrity rule).
/// </summary>
public sealed class KnowledgeOptions
{
    public const string SectionName = "Knowledge";

    /// <summary>
    /// True when the host knowledge surface (synthesis overlay, answer
    /// workflow, MCP tool surface, AI register entry) is wired. Default
    /// false, so CI and test hosts keep the pre-M24 shape (#111).
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The synthesis provider preset: "mistral" (EU-hosted service API)
    /// or "local-openai-compatible" (in-house runtime). Default "mistral".
    /// </summary>
    public string Provider { get; set; } = "mistral";

    /// <summary>
    /// The cosine similarity a top hit must reach for an answer to count
    /// as grounded (TDS 9.3.4). Default zero: the deterministic CI
    /// embeddings are content-hash based, not semantic; the deployment
    /// with semantic embeddings configures the real threshold here.
    /// </summary>
    public float GroundingThreshold { get; set; }

    /// <summary>
    /// The default maximum cosine hits per question, clamped to one to
    /// ten before it reaches the retrieval service.
    /// </summary>
    public int MaxChunks { get; set; } = 5;

    /// <summary>The Mistral preset (EU-hosted service API).</summary>
    public MistralSynthesisOptions Mistral { get; set; } = new();

    /// <summary>The local OpenAI-compatible runtime preset (in-house).</summary>
    public LocalOpenAiCompatibleOptions LocalOpenAiCompatible { get; set; } = new();

    /// <summary>Shared synthesis tuning for both presets.</summary>
    public SynthesisTuningOptions Synthesis { get; set; } = new();
}

/// <summary>The Mistral API preset (EU-hosted service, EU data residency).</summary>
public sealed class MistralSynthesisOptions
{
    /// <summary>The OpenAI-compatible API base URL.</summary>
    public string BaseUrl { get; set; } = "https://api.mistral.ai/v1";

    /// <summary>The chat model for answer synthesis.</summary>
    public string ChatModel { get; set; } = "mistral-large-latest";

    /// <summary>The API key; blank leaves the Authorization header off (local gateways).</summary>
    public string? ApiKey { get; set; }
}

/// <summary>The local OpenAI-compatible runtime preset (in-house, e.g. Ollama).</summary>
public sealed class LocalOpenAiCompatibleOptions
{
    /// <summary>The OpenAI-compatible API base URL.</summary>
    public string BaseUrl { get; set; } = "http://localhost:11434/v1";

    /// <summary>The chat model for answer synthesis.</summary>
    public string ChatModel { get; set; } = "llama3.1";

    /// <summary>The API key; blank leaves the Authorization header off.</summary>
    public string? ApiKey { get; set; }
}

/// <summary>Shared synthesis tuning for both provider presets.</summary>
public sealed class SynthesisTuningOptions
{
    /// <summary>The sampling temperature; low keeps answers close to the citations.</summary>
    public double Temperature { get; set; } = 0.2;

    /// <summary>The maximum generated tokens per answer.</summary>
    public int MaxTokens { get; set; } = 800;
}
