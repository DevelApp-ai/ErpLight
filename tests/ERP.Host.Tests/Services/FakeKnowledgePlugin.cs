namespace ERP.Plugin.KnowledgeActivation.Answers;

/// <summary>
/// The test double of the Knowledge Activation plugin's answer surface
/// (M24 part 4): the host binds the real plugin by reflection (the
/// host project carries no plugin reference), so the tests substitute
/// this fake surface, whose type names, property names and method
/// shape mirror the real plugin contract exactly. The host resolves
/// these types through IKnowledgePluginTypeResolver with the test
/// assembly, which exercises the same reflection path production
/// uses on the loaded plugin assembly.
/// </summary>
public sealed record KnowledgeAnswerRequest(
    string Question,
    IReadOnlyList<string> ContextChunks,
    IReadOnlyList<string> Citations);

public interface IAnswerSynthesisProvider
{
    Task<string> SynthesizeAsync(KnowledgeAnswerRequest request, CancellationToken cancellationToken = default);
}

public sealed record ChunkCitation(int Index, string SourceKey, string Citation);

public sealed record KnowledgeChunkHit(
    Guid ChunkId,
    string SourceKey,
    string SourceTitle,
    string Citation,
    string Content,
    float Similarity,
    bool GraphJoined);

public sealed record KnowledgeAnswer(
    string Answer,
    bool Grounded,
    float TopSimilarity,
    IReadOnlyList<ChunkCitation> Citations,
    IReadOnlyList<KnowledgeChunkHit> SupportingChunks);

/// <summary>
/// The fake answer service: returns the configured answer (or fails
/// when configured with null) and records what the host asked, so the
/// flow tests can assert the mapping and the forwarding.
/// </summary>
public sealed class KnowledgeAnswerService
{
    private readonly KnowledgeAnswer? _answer;

    public KnowledgeAnswerService(KnowledgeAnswer? answer)
    {
        _answer = answer;
    }

    public string? LastQuestion { get; private set; }

    public int? LastMaxChunks { get; private set; }

    public Task<KnowledgeAnswer> AnswerAsync(
        string question,
        int maxChunks = 5,
        CancellationToken cancellationToken = default)
    {
        LastQuestion = question;
        LastMaxChunks = maxChunks;
        if (_answer is null)
        {
            throw new InvalidOperationException("the fake knowledge answer service failed on purpose");
        }

        return Task.FromResult(_answer);
    }
}
