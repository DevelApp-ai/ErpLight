using System.Net;
using ERP.Host.Services.Knowledge;
using Microsoft.Extensions.Options;

namespace ERP.Host.Tests.Services;

/// <summary>
/// M24 part 4 tests (TDS v3.0 section 9.3): the OpenAI-compatible
/// answer synthesis provider over the Mistral and local presets
/// (Legaldesk convention). The provider is fail-closed: only a
/// well-formed success response with non-blank content yields an
/// answer; every degenerate shape is an exception, never an empty
/// uncited answer (the 9.3.4 answer-integrity rule).
/// </summary>
public class OpenAiCompatibleSynthesisProviderTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _respond;

        public FakeHandler(Func<HttpResponseMessage> respond) => _respond = respond;

        public HttpRequestMessage? LastRequest { get; private set; }

        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastRequestBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return _respond();
        }
    }

    private static KnowledgeOptions Options(string provider = "mistral") => new()
    {
        Provider = provider,
        GroundingThreshold = 0.75f
    };

    private static OpenAiCompatibleSynthesisProvider Provider(
        FakeHandler handler,
        KnowledgeOptions options)
        // Fully qualified: the local Options helper would otherwise
        // shadow the Microsoft.Extensions.Options type.
        => new(new HttpClient(handler), Microsoft.Extensions.Options.Options.Create(options));

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private static KnowledgeSynthesisPrompt Prompt() => new(
        "What is the notice period?",
        new[] { "The agreement may be terminated with 30 days notice.", "Notice must be in writing." },
        new[] { "Supply Agreement ACME, 2. Liability", "Supply Agreement ACME, 3. Termination" });

    [Fact]
    public async Task SynthesizeAsync_ParsesTheMessageContent()
    {
        // Arrange
        var handler = new FakeHandler(() => Json(
            """{"choices":[{"message":{"content":"  The notice period is 30 days [1].  "}}]}"""));
        var provider = Provider(handler, Options());

        // Act
        var answer = await provider.SynthesizeAsync(Prompt());

        // Assert: the content is returned trimmed.
        Assert.Equal("The notice period is 30 days [1].", answer);
    }

    [Fact]
    public async Task SynthesizeAsync_PostsToTheConfiguredPresetEndpoint()
    {
        // Arrange
        var handler = new FakeHandler(() => Json(
            """{"choices":[{"message":{"content":"answer [1]"}}]}"""));
        var options = Options();
        options.Mistral.ApiKey = "secret-key";
        options.Mistral.ChatModel = "mistral-small-latest";
        var provider = Provider(handler, options);

        // Act
        await provider.SynthesizeAsync(Prompt());

        // Assert: the mistral preset drives the endpoint, the model and
        // the bearer token.
        Assert.Equal("https://api.mistral.ai/v1/chat/completions", handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal("Bearer", handler.LastRequest.Headers.Authorization!.Scheme);
        Assert.Equal("secret-key", handler.LastRequest.Headers.Authorization.Parameter);
        Assert.Contains("mistral-small-latest", handler.LastRequestBody);
        Assert.Equal("mistral-openai-compatible", provider.ProviderName);
    }

    [Fact]
    public async Task SynthesizeAsync_LocalPresetUsesTheLocalRuntime()
    {
        // Arrange
        var handler = new FakeHandler(() => Json(
            """{"choices":[{"message":{"content":"answer [1]"}}]}"""));
        var options = Options("local-openai-compatible");
        options.LocalOpenAiCompatible.BaseUrl = "http://localhost:11434/v1";
        options.LocalOpenAiCompatible.ChatModel = "llama3.1";
        var provider = Provider(handler, options);

        // Act
        await provider.SynthesizeAsync(Prompt());

        // Assert: the local preset drives the endpoint and the model,
        // and no bearer token is sent (the key is blank).
        Assert.Equal("http://localhost:11434/v1/chat/completions", handler.LastRequest!.RequestUri!.ToString());
        Assert.Null(handler.LastRequest.Headers.Authorization);
        Assert.Contains("llama3.1", handler.LastRequestBody);
        Assert.Equal("local-openai-compatible", provider.ProviderName);
    }

    [Fact]
    public async Task SynthesizeAsync_PromptCarriesQuestionCitationsAndInstruction()
    {
        // Arrange
        var handler = new FakeHandler(() => Json(
            """{"choices":[{"message":{"content":"answer [1]"}}]}"""));
        var provider = Provider(handler, Options());

        // Act
        await provider.SynthesizeAsync(Prompt());

        // Assert: the user prompt carries the question, the numbered
        // citation labels with their excerpts, and the cited-only
        // instruction; the system prompt pins the assistant role.
        Assert.Contains("What is the notice period?", handler.LastRequestBody);
        Assert.Contains("[1] Supply Agreement ACME, 2. Liability", handler.LastRequestBody);
        Assert.Contains("[2] Supply Agreement ACME, 3. Termination", handler.LastRequestBody);
        Assert.Contains("30 days notice", handler.LastRequestBody);
        Assert.Contains("Answer only from the provided citations", handler.LastRequestBody);
        Assert.Contains("knowledge assistant", handler.LastRequestBody);
    }

    [Fact]
    public async Task SynthesizeAsync_EmptyContent_FailsClosed()
    {
        // Arrange
        var handler = new FakeHandler(() => Json(
            """{"choices":[{"message":{"content":"   "}}]}"""));
        var provider = Provider(handler, Options());

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.SynthesizeAsync(Prompt()));

        // Assert
        Assert.Contains("empty content", exception.Message);
    }

    [Fact]
    public async Task SynthesizeAsync_MissingChoices_FailsClosed()
    {
        // Arrange
        var handler = new FakeHandler(() => Json("""{"id":"x"}"""));
        var provider = Provider(handler, Options());

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.SynthesizeAsync(Prompt()));

        // Assert
        Assert.Contains("choices", exception.Message);
    }

    [Fact]
    public async Task SynthesizeAsync_NonSuccessStatus_FailsClosed()
    {
        // Arrange
        var handler = new FakeHandler(() => Json("""{"error":"overloaded"}""", HttpStatusCode.ServiceUnavailable));
        var provider = Provider(handler, Options());

        // Act
        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => provider.SynthesizeAsync(Prompt()));

        // Assert
        Assert.Contains("503", exception.Message);
    }

    [Fact]
    public async Task SynthesizeAsync_NoContextChunks_FailsClosed()
    {
        // Arrange
        var handler = new FakeHandler(() => Json(
            """{"choices":[{"message":{"content":"answer"}}]}"""));
        var provider = Provider(handler, Options());
        var prompt = new KnowledgeSynthesisPrompt("question", Array.Empty<string>(), Array.Empty<string>());

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.SynthesizeAsync(prompt));

        // Assert: synthesis without context never reaches the provider;
        // parametric-memory answers cannot masquerade as sourced.
        Assert.Contains("context chunk", exception.Message);
        Assert.Null(handler.LastRequest);
    }
}
