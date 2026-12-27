using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace ERP.Host.Services.Knowledge;

/// <summary>
/// The OpenAI-compatible answer synthesis provider (TDS v3.0 section
/// 9.3, milestone M24 part 4): one client for the two org-approved
/// presets, following the Legaldesk OpenAiCompatibleAnswerSynthesisProvider
/// convention: the Mistral API (EU-hosted service, EU data residency)
/// or a local OpenAI-compatible runtime (in-house). The provider is
/// fail-closed by design: a non-success status, a malformed body, a
/// missing message content or blank content is an exception, never a
/// silently empty answer, so the cited-answer contract (9.3.4) cannot
/// degrade into uncited guessing. The prompt carries only the
/// question, the numbered citation excerpts and the instruction to
/// answer only from the citations and cite as [n].
/// </summary>
public sealed class OpenAiCompatibleSynthesisProvider : IHostAnswerSynthesis
{
    private readonly HttpClient _httpClient;
    private readonly KnowledgeOptions _options;

    public OpenAiCompatibleSynthesisProvider(HttpClient httpClient, IOptions<KnowledgeOptions> options)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
    }

    /// <summary>
    /// The provider preset name for logs and evidence records.
    /// </summary>
    public string ProviderName => UseLocalRuntime()
        ? "local-openai-compatible"
        : "mistral-openai-compatible";

    /// <inheritdoc />
    public async Task<string> SynthesizeAsync(KnowledgeSynthesisPrompt prompt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        // Fail closed: a synthesis request without context chunks would
        // invite the model to answer from parametric memory, which breaks
        // the cited-answer contract (9.3.4).
        if (prompt.ContextChunks.Count == 0)
        {
            throw new InvalidOperationException(
                "Answer synthesis requires at least one context chunk; the request fails closed.");
        }

        var (baseUrl, model, apiKey) = ResolveProviderSettings();
        var endpoint = $"{baseUrl.TrimEnd('/')}/chat/completions";
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint);

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        var payload = new
        {
            model,
            temperature = _options.Synthesis.Temperature,
            max_tokens = _options.Synthesis.MaxTokens,
            messages = new[]
            {
                new
                {
                    role = "system",
                    content = "You are the knowledge assistant of an ERP system. Answer only from the provided citations and keep the answer concise."
                },
                new { role = "user", content = BuildPrompt(prompt) }
            }
        };

        httpRequest.Content = new StringContent(
            JsonSerializer.Serialize(payload),
            Encoding.UTF8,
            "application/json");

        using var response = await _httpClient.SendAsync(httpRequest, cancellationToken);

        // Fail closed: a degraded upstream is an error, never a
        // synthesized answer the citations cannot support.
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"The answer synthesis request to '{ProviderName}' failed with status {(int)response.StatusCode}.");
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return ParseAnswer(body);
    }

    private (string BaseUrl, string Model, string? ApiKey) ResolveProviderSettings()
    {
        if (UseLocalRuntime())
        {
            return (
                _options.LocalOpenAiCompatible.BaseUrl,
                _options.LocalOpenAiCompatible.ChatModel,
                _options.LocalOpenAiCompatible.ApiKey);
        }

        return (
            _options.Mistral.BaseUrl,
            _options.Mistral.ChatModel,
            _options.Mistral.ApiKey);
    }

    private bool UseLocalRuntime()
        => string.Equals(_options.Provider, "local-openai-compatible", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Builds the synthesis prompt: the question, the numbered citation
    /// excerpts, and the instruction to answer only from the citations
    /// and cite as [n], mirroring the Legaldesk prompt shape.
    /// </summary>
    internal static string BuildPrompt(KnowledgeSynthesisPrompt prompt)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"Question: {prompt.Question}");
        builder.AppendLine();
        builder.AppendLine("Citations:");
        for (var index = 0; index < prompt.ContextChunks.Count; index++)
        {
            var citation = index < prompt.Citations.Count ? prompt.Citations[index].Trim() : $"source {index + 1}";
            builder.AppendLine($"[{index + 1}] {citation}");
            builder.AppendLine(prompt.ContextChunks[index]);
            builder.AppendLine();
        }

        builder.Append("Respond with a short answer and include citation numbers like [1], [2]. Answer only from the provided citations.");
        return builder.ToString();
    }

    /// <summary>
    /// Parses the OpenAI-compatible chat completion response; fail-closed
    /// on every degenerate shape (missing choices, missing message,
    /// blank content).
    /// </summary>
    internal static string ParseAnswer(string responseBody)
    {
        using var document = JsonDocument.Parse(responseBody);
        var root = document.RootElement;

        if (!root.TryGetProperty("choices", out var choices)
            || choices.ValueKind != JsonValueKind.Array
            || choices.GetArrayLength() == 0)
        {
            throw new InvalidOperationException(
                "The answer synthesis response did not contain choices; the provider fails closed.");
        }

        var firstChoice = choices[0];
        if (!firstChoice.TryGetProperty("message", out var message)
            || !message.TryGetProperty("content", out var contentElement))
        {
            throw new InvalidOperationException(
                "The answer synthesis response did not contain message content; the provider fails closed.");
        }

        var content = contentElement.ValueKind == JsonValueKind.String
            ? contentElement.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidOperationException(
                "The answer synthesis response returned empty content; the provider fails closed.");
        }

        return content.Trim();
    }
}
