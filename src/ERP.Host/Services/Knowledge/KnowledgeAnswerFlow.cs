using System.Reflection;

namespace ERP.Host.Services.Knowledge;

/// <summary>
/// One citation of a host answer view (TDS v3.0 section 9.3, milestone
/// M24 part 4): the host-owned mirror of the plugin's ChunkCitation.
/// </summary>
/// <param name="Index">The one-based citation number.</param>
/// <param name="SourceKey">The stable business identifier of the cited source.</param>
/// <param name="Citation">The citation label (for example "Supply Agreement ACME, 2. Liability").</param>
public sealed record KnowledgeCitationView(int Index, string SourceKey, string Citation);

/// <summary>
/// One supporting chunk of a host answer view (TDS v3.0 section 9.3,
/// milestone M24 part 4): the host-owned mirror of the plugin's
/// KnowledgeChunkHit, reduced to the fields the host surfaces carry
/// (workflow evidence, MCP tool results).
/// </summary>
/// <param name="ChunkId">The chunk row id.</param>
/// <param name="SourceKey">The stable business identifier of the source.</param>
/// <param name="SourceTitle">The display title of the source.</param>
/// <param name="Citation">The citation label of the chunk.</param>
/// <param name="Content">The chunk text.</param>
/// <param name="Similarity">The cosine similarity to the query, zero for graph-joined hits.</param>
/// <param name="GraphJoined">True when the chunk link traversal, not the vector search, picked the chunk.</param>
public sealed record KnowledgeChunkView(
    Guid ChunkId,
    string SourceKey,
    string SourceTitle,
    string Citation,
    string Content,
    float Similarity,
    bool GraphJoined);

/// <summary>
/// The host answer view (TDS v3.0 section 9.3, milestone M24 part 4):
/// the answer text with its citations and supporting chunks, the
/// host-owned mirror of the plugin's KnowledgeAnswer. The
/// answer-integrity rule (9.3.4) stays structural: an ungrounded answer
/// carries no citations and no supporting chunks.
/// </summary>
/// <param name="Answer">The answer text.</param>
/// <param name="Grounded">True when the answer is grounded in retrieved context.</param>
/// <param name="TopSimilarity">The cosine similarity of the top supporting chunk.</param>
/// <param name="Citations">The numbered citations, in context order.</param>
/// <param name="SupportingChunks">The retrieved context chunks, cosine hits first, graph-joined neighbours after.</param>
public sealed record KnowledgeAnswerView(
    string Answer,
    bool Grounded,
    float TopSimilarity,
    IReadOnlyList<KnowledgeCitationView> Citations,
    IReadOnlyList<KnowledgeChunkView> SupportingChunks);

/// <summary>
/// The host answer flow seam (TDS v3.0 sections 6.9 and 9.3, milestone
/// M24 part 4): the Elsa knowledge workflow and the MCP tool surface
/// answer questions through this host-owned interface; the plugin's
/// answer service is never invoked directly by them.
/// </summary>
public interface IKnowledgeAnswerFlow
{
    /// <summary>
    /// Answers one question from the current corpus, with citations.
    /// </summary>
    /// <param name="question">The question asked.</param>
    /// <param name="maxChunks">The maximum number of cosine hits, one to ten.</param>
    /// <exception cref="ArgumentException">The question is blank.</exception>
    /// <exception cref="InvalidOperationException">The Knowledge Activation plugin surface is not available; the flow fails closed.</exception>
    Task<KnowledgeAnswerView> AnswerAsync(string question, int maxChunks, CancellationToken cancellationToken = default);
}

/// <summary>
/// The plugin-backed IKnowledgeAnswerFlow implementation (TDS v3.0
/// section 9.3, milestone M24 part 4): resolves the plugin's
/// KnowledgeAnswerService from the host container (the plugin
/// registered it during its ConfigureServices), invokes AnswerAsync by
/// reflection (the host compiles without any plugin reference) and maps
/// the returned record into the host answer view by property name,
/// failing hard on a drifted contract. The plugin answer service is
/// only registered when the knowledge wiring ran, so a missing
/// registration fails closed.
/// </summary>
public sealed class PluginKnowledgeAnswerFlow : IKnowledgeAnswerFlow
{
    private readonly IServiceProvider _services;
    private readonly IKnowledgePluginTypeResolver _typeResolver;

    public PluginKnowledgeAnswerFlow(
        IServiceProvider services,
        IKnowledgePluginTypeResolver typeResolver)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _typeResolver = typeResolver ?? throw new ArgumentNullException(nameof(typeResolver));
    }

    /// <inheritdoc />
    public async Task<KnowledgeAnswerView> AnswerAsync(string question, int maxChunks, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        if (maxChunks is < 1 or > 10)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChunks), maxChunks, "The chunk limit must be between one and ten.");
        }

        var types = _typeResolver.Resolve()
            ?? throw new InvalidOperationException(
                "The Knowledge Activation plugin surface is not available: the plugin is not loaded, so no answer is synthesized.");
        var instance = _services.GetService(types.AnswerServiceType)
            ?? throw new InvalidOperationException(
                "The Knowledge Activation answer service is not registered; the host knowledge wiring did not run, so no answer is synthesized.");

        Task invocation;
        try
        {
            invocation = (Task?)types.AnswerMethod.Invoke(instance, new object[] { question, maxChunks, cancellationToken })
                ?? throw new InvalidOperationException(
                    "The Knowledge Activation answer service returned no task; the flow fails closed.");
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            // Reflection wraps the plugin's own failure; the plugin's
            // exception surfaces unchanged, never hidden behind the
            // reflection wrapper.
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
        await invocation.ConfigureAwait(false);

        var result = invocation.GetType().GetProperty("Result")?.GetValue(invocation)
            ?? throw new InvalidOperationException(
                "The Knowledge Activation answer task carried no result; the flow fails closed.");
        return MapAnswer(result);
    }

    /// <summary>
    /// Maps the plugin's KnowledgeAnswer record into the host answer
    /// view by property name; a drifted contract is a hard failure.
    /// </summary>
    private static KnowledgeAnswerView MapAnswer(object answer)
    {
        var citations = KnowledgeReflection.ReadCollection(answer, "Citations")
            .Select(citation => new KnowledgeCitationView(
                KnowledgeReflection.RequireInt(citation, "Index"),
                KnowledgeReflection.RequireString(citation, "SourceKey"),
                KnowledgeReflection.RequireString(citation, "Citation")))
            .ToList();

        var chunks = KnowledgeReflection.ReadCollection(answer, "SupportingChunks")
            .Select(chunk => new KnowledgeChunkView(
                KnowledgeReflection.RequireGuid(chunk, "ChunkId"),
                KnowledgeReflection.RequireString(chunk, "SourceKey"),
                KnowledgeReflection.RequireString(chunk, "SourceTitle"),
                KnowledgeReflection.RequireString(chunk, "Citation"),
                KnowledgeReflection.RequireString(chunk, "Content"),
                KnowledgeReflection.RequireFloat(chunk, "Similarity"),
                KnowledgeReflection.RequireBool(chunk, "GraphJoined")))
            .ToList();

        return new KnowledgeAnswerView(
            KnowledgeReflection.RequireString(answer, "Answer"),
            KnowledgeReflection.RequireBool(answer, "Grounded"),
            KnowledgeReflection.RequireFloat(answer, "TopSimilarity"),
            citations,
            chunks);
    }
}
