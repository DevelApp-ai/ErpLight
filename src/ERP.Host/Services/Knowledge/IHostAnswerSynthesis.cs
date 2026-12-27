namespace ERP.Host.Services.Knowledge;

/// <summary>
/// One synthesis prompt of the host answer surface (TDS v3.0 section
/// 9.3, milestone M24 part 4): the question, the retrieved context
/// chunk texts in context order, and their citation labels in the same
/// order. This is the host-owned mirror of the plugin's
/// KnowledgeAnswerRequest; the DispatchProxy bridge maps between the
/// two, so the host compiles without any plugin reference.
/// </summary>
/// <param name="Question">The question asked.</param>
/// <param name="ContextChunks">The retrieved context chunk texts, in context order.</param>
/// <param name="Citations">The citation labels of the context chunks, in the same order.</param>
public sealed record KnowledgeSynthesisPrompt(
    string Question,
    IReadOnlyList<string> ContextChunks,
    IReadOnlyList<string> Citations);

/// <summary>
/// The host-owned answer synthesis contract (TDS v3.0 section 9.3,
/// milestone M24 part 4): the host implements it with the Mistral or
/// local OpenAI-compatible providers (EU data residency, Legaldesk
/// convention), and the DispatchProxy bridge exposes the
/// implementation under the plugin's IAnswerSynthesisProvider
/// interface at runtime, without a compile-time plugin reference.
/// Synthesis sees only retrieved context and citations, never the
/// database, so the cited-answer contract holds for every
/// implementation.
/// </summary>
public interface IHostAnswerSynthesis
{
    /// <summary>
    /// Synthesizes one answer from the retrieved context.
    /// </summary>
    /// <param name="prompt">The question with its retrieved context and citations.</param>
    /// <exception cref="InvalidOperationException">The prompt carries no context chunks; the provider fails closed.</exception>
    Task<string> SynthesizeAsync(KnowledgeSynthesisPrompt prompt, CancellationToken cancellationToken = default);
}
