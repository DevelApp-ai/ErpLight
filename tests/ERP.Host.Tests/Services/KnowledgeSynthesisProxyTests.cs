using ERP.Host.Services.Knowledge;

namespace ERP.Host.Tests.Services;

/// <summary>
/// M24 part 4 tests (TDS v3.0 section 9.3): the DispatchProxy bridge
/// between the host-owned synthesis implementation and the plugin's
/// IAnswerSynthesisProvider interface, resolved at runtime. The proxy
/// implements the fake plugin interface and forwards
/// SynthesizeAsync(request, ct) with the request mapped by property
/// name; anything else crossing the bridge is a hard failure.
/// </summary>
public class KnowledgeSynthesisProxyTests
{
    private sealed class RecordingSynthesis : IHostAnswerSynthesis
    {
        public KnowledgeSynthesisPrompt? LastPrompt { get; private set; }

        public string Result { get; set; } = "synthesized answer";

        public Task<string> SynthesizeAsync(KnowledgeSynthesisPrompt prompt, CancellationToken cancellationToken = default)
        {
            LastPrompt = prompt;
            return Task.FromResult(Result);
        }
    }

    private interface IUnexpectedProvider
    {
        Task<string> SomethingElseAsync(string input, CancellationToken cancellationToken = default);
    }

    [Fact]
    public async Task SynthesizeAsync_ForwardsTheMappedPromptToTheHostImplementation()
    {
        // Arrange
        var inner = new RecordingSynthesis();
        var proxy = (ERP.Plugin.KnowledgeActivation.Answers.IAnswerSynthesisProvider)KnowledgeSynthesisProxy.Create(
            typeof(ERP.Plugin.KnowledgeActivation.Answers.IAnswerSynthesisProvider),
            inner);

        // Act
        var answer = await proxy.SynthesizeAsync(new ERP.Plugin.KnowledgeActivation.Answers.KnowledgeAnswerRequest(
            "What is the notice period?",
            new[] { "chunk one", "chunk two" },
            new[] { "Supply Agreement ACME, 2. Liability", "Supply Agreement ACME, 3. Termination" }));

        // Assert: the request mapped by property name and the host
        // implementation's result returned to the caller.
        Assert.Equal("synthesized answer", answer);
        Assert.Equal("What is the notice period?", inner.LastPrompt!.Question);
        Assert.Equal(new[] { "chunk one", "chunk two" }, inner.LastPrompt.ContextChunks);
        Assert.Equal(
            new[] { "Supply Agreement ACME, 2. Liability", "Supply Agreement ACME, 3. Termination" },
            inner.LastPrompt.Citations);
    }

    [Fact]
    public async Task Invoke_UnexpectedMethod_FailsClosed()
    {
        // Arrange: the proxy only carries SynthesizeAsync calls; any
        // other method on the implemented interface is a wiring fault.
        var inner = new RecordingSynthesis();
        var proxy = (IUnexpectedProvider)KnowledgeSynthesisProxy.Create(typeof(IUnexpectedProvider), inner);

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => proxy.SomethingElseAsync("input"));

        // Assert
        Assert.Contains("SynthesizeAsync", exception.Message);
    }

    [Fact]
    public void Create_NonInterfaceType_Refused()
    {
        // Arrange
        var inner = new RecordingSynthesis();

        // Act
        var exception = Assert.Throws<ArgumentException>(
            () => KnowledgeSynthesisProxy.Create(typeof(RecordingSynthesis), inner));

        // Assert
        Assert.Contains("interface", exception.Message);
    }
}
