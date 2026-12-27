using ERP.Host.Services.Knowledge;

namespace ERP.Host.Tests.Services;

/// <summary>
/// M24 part 4 tests (TDS v3.0 section 9.3): the plugin-backed answer
/// flow facade. The facade resolves the plugin's answer service from
/// the host container, invokes AnswerAsync by reflection and maps the
/// returned record into the host answer view by property name, using
/// the fake plugin surface from the test assembly through the same
/// reflection path production uses on the loaded plugin assembly. The
/// flow fails closed when the plugin surface is unavailable or not
/// registered.
/// </summary>
public class KnowledgeAnswerFlowTests
{
    private sealed class FakeResolver : IKnowledgePluginTypeResolver
    {
        private readonly KnowledgePluginTypes? _value;

        public FakeResolver(KnowledgePluginTypes? value) => _value = value;

        public KnowledgePluginTypes? Resolve() => _value;
    }

    private static KnowledgePluginTypes TestAssemblyTypes()
        => KnowledgePluginTypes.FromAssembly(
            typeof(ERP.Plugin.KnowledgeActivation.Answers.KnowledgeAnswerService).Assembly);

    private static ERP.Plugin.KnowledgeActivation.Answers.KnowledgeAnswer GroundedAnswer() => new(
        "The notice period is 30 days [1].",
        Grounded: true,
        TopSimilarity: 0.92f,
        new[]
        {
            new ERP.Plugin.KnowledgeActivation.Answers.ChunkCitation(1, "supply-agreement-acme", "Supply Agreement ACME, 2. Liability")
        },
        new[]
        {
            new ERP.Plugin.KnowledgeActivation.Answers.KnowledgeChunkHit(
                Guid.NewGuid(),
                "supply-agreement-acme",
                "Supply Agreement ACME",
                "Supply Agreement ACME, 2. Liability",
                "The agreement may be terminated with 30 days notice.",
                0.92f,
                GraphJoined: false),
            new ERP.Plugin.KnowledgeActivation.Answers.KnowledgeChunkHit(
                Guid.NewGuid(),
                "supply-agreement-acme",
                "Supply Agreement ACME",
                "Supply Agreement ACME, 3. Termination",
                "Notice must be in writing.",
                0f,
                GraphJoined: true)
        });

    private static ERP.Plugin.KnowledgeActivation.Answers.KnowledgeAnswer UngroundedAnswer() => new(
        "No grounded sources were found for this question in the knowledge corpus, so no answer is synthesized.",
        Grounded: false,
        TopSimilarity: 0f,
        Array.Empty<ERP.Plugin.KnowledgeActivation.Answers.ChunkCitation>(),
        Array.Empty<ERP.Plugin.KnowledgeActivation.Answers.KnowledgeChunkHit>());

    private static (PluginKnowledgeAnswerFlow Flow, ERP.Plugin.KnowledgeActivation.Answers.KnowledgeAnswerService Service) Harness(
        ERP.Plugin.KnowledgeActivation.Answers.KnowledgeAnswer? answer,
        bool registerService = true,
        KnowledgePluginTypes? types = null,
        bool pluginUnavailable = false)
    {
        var service = new ERP.Plugin.KnowledgeActivation.Answers.KnowledgeAnswerService(answer);
        var services = new ServiceCollection();
        if (registerService)
        {
            services.AddSingleton(service);
        }

        // pluginUnavailable models the plugin not being loaded: the
        // resolver reports no surface at all, which a plain null types
        // argument cannot express (it is the "use the default" case).
        services.AddSingleton<IKnowledgePluginTypeResolver>(new FakeResolver(
            pluginUnavailable ? null : types ?? TestAssemblyTypes()));
        services.AddScoped<IKnowledgeAnswerFlow, PluginKnowledgeAnswerFlow>();
        var provider = services.BuildServiceProvider();
        var scope = provider.CreateScope();
        // The null forgiving operator cannot follow an as type directly
        // (the parser reads it as part of the type), so the cast is
        // parenthesized before the flow is returned.
        var flow = (scope.ServiceProvider.GetRequiredService<IKnowledgeAnswerFlow>() as PluginKnowledgeAnswerFlow)!;
        return (flow, service);
    }

    [Fact]
    public async Task AnswerAsync_MapsThePluginAnswerIntoTheHostView()
    {
        // Arrange
        var (flow, _) = Harness(GroundedAnswer());

        // Act
        var view = await flow.AnswerAsync("What is the notice period?", 5);

        // Assert: the mapped view carries the answer text, the grounded
        // flag, the top similarity, the citations and the supporting
        // chunks, cosine hits first, graph-joined neighbours after.
        Assert.Equal("The notice period is 30 days [1].", view.Answer);
        Assert.True(view.Grounded);
        Assert.Equal(0.92f, view.TopSimilarity);
        var citation = Assert.Single(view.Citations);
        Assert.Equal(1, citation.Index);
        Assert.Equal("supply-agreement-acme", citation.SourceKey);
        Assert.Equal("Supply Agreement ACME, 2. Liability", citation.Citation);
        Assert.Equal(2, view.SupportingChunks.Count);
        Assert.Equal("The agreement may be terminated with 30 days notice.", view.SupportingChunks[0].Content);
        Assert.False(view.SupportingChunks[0].GraphJoined);
        Assert.True(view.SupportingChunks[1].GraphJoined);
        Assert.Equal(0f, view.SupportingChunks[1].Similarity);
    }

    [Fact]
    public async Task AnswerAsync_ForwardsQuestionAndChunkBudget()
    {
        // Arrange
        var (flow, service) = Harness(GroundedAnswer());

        // Act
        await flow.AnswerAsync("  What is the notice period?  ", 7);

        // Assert: the question and the chunk budget reach the plugin's
        // answer service unmodified.
        Assert.Equal("  What is the notice period?  ", service.LastQuestion);
        Assert.Equal(7, service.LastMaxChunks);
    }

    [Fact]
    public async Task AnswerAsync_UngroundedAnswer_MapsWithoutCitations()
    {
        // Arrange
        var (flow, _) = Harness(UngroundedAnswer());

        // Act
        var view = await flow.AnswerAsync("an obscure question", 5);

        // Assert: the answer-integrity rule (9.3.4) stays structural
        // through the mapping: ungrounded answers carry no citations
        // and no supporting chunks.
        Assert.False(view.Grounded);
        Assert.Empty(view.Citations);
        Assert.Empty(view.SupportingChunks);
    }

    [Fact]
    public async Task AnswerAsync_PluginUnavailable_FailsClosed()
    {
        // Arrange: the resolver reports no plugin surface.
        var (flow, _) = Harness(GroundedAnswer(), pluginUnavailable: true);

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => flow.AnswerAsync("a question", 5));

        // Assert
        Assert.Contains("not available", exception.Message);
    }

    [Fact]
    public async Task AnswerAsync_PluginServiceNotRegistered_FailsClosed()
    {
        // Arrange: the plugin types resolve, but the answer service was
        // never registered in the container.
        var (flow, _) = Harness(GroundedAnswer(), registerService: false);

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => flow.AnswerAsync("a question", 5));

        // Assert
        Assert.Contains("not registered", exception.Message);
    }

    [Fact]
    public async Task AnswerAsync_PluginFailure_SurfacesTheFailure()
    {
        // Arrange: the fake service throws on purpose.
        var (flow, _) = Harness(null);

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => flow.AnswerAsync("a question", 5));

        // Assert: the plugin failure is loud, never a silent empty
        // answer.
        Assert.Contains("fake knowledge answer service failed", exception.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AnswerAsync_BlankQuestion_Refused(string question)
    {
        // Arrange
        var (flow, _) = Harness(GroundedAnswer());

        // Act
        await Assert.ThrowsAsync<ArgumentException>(() => flow.AnswerAsync(question, 5));

        // Assert: nothing reached the plugin service.
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public async Task AnswerAsync_OutOfRangeChunkBudget_Refused(int maxChunks)
    {
        // Arrange
        var (flow, _) = Harness(GroundedAnswer());

        // Act
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => flow.AnswerAsync("a question", maxChunks));

        // Assert: nothing reached the plugin service.
    }
}
