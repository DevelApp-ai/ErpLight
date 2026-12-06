using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ERP.SharedKernel.Events;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ERP.Host.Services.Postmaster;

/// <summary>
/// Outbound Postmaster transport (TDS v2.0 §4.6 leg 3, milestone M12):
/// delivers dispatched integration events to Postmaster as
/// service-to-group messages on the <c>/rt/notify/group/{group}</c>
/// route, which persists them for offline consumers and pushes them to
/// connected SignalR clients (M10 fan-out). The event JSON (camelCase)
/// travels in the message <c>Content</c>; the message <c>Metadata</c>
/// carries the ErpLight convention
/// <c>{"messageType":"...","correlationId":"..."}</c>; the correlation id
/// also rides the X-Correlation-ID header. Non-success responses throw so
/// the outbox dispatcher retries the whole delivery with backoff.
/// </summary>
public class PostmasterTransport : IOutboxExternalPublisher
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly PostmasterOptions _options;
    private readonly ILogger<PostmasterTransport> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PostmasterTransport"/>
    /// class.
    /// </summary>
    /// <param name="httpClient">The HTTP client (BaseAddress = Postmaster base URL).</param>
    /// <param name="options">The Postmaster options.</param>
    /// <param name="logger">The logger.</param>
    public PostmasterTransport(HttpClient httpClient, IOptions<PostmasterOptions> options, ILogger<PostmasterTransport> logger)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var contentJson = JsonSerializer.Serialize(integrationEvent, integrationEvent.GetType(), JsonOptions);
        var metadataJson = JsonSerializer.Serialize(new OutboundMetadata
        {
            MessageType = integrationEvent.EventType,
            CorrelationId = integrationEvent.CorrelationId
        }, JsonOptions);

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/rt/notify/group/{Uri.EscapeDataString(_options.Group)}")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new PostmasterMessageBody
                {
                    Content = contentJson,
                    Metadata = metadataJson
                }, JsonOptions),
                Encoding.UTF8,
                "application/json")
        };

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.BearerToken);
        if (!string.IsNullOrEmpty(integrationEvent.CorrelationId))
        {
            request.Headers.Add("X-Correlation-ID", integrationEvent.CorrelationId);
        }

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Postmaster transport publish of {integrationEvent.EventType} failed with status {(int)response.StatusCode} ({response.StatusCode})");
        }

        _logger.LogInformation(
            "Postmaster: published {EventType} {EventId} to group {Group}",
            integrationEvent.EventType, integrationEvent.EventId, _options.Group);
    }

    private sealed class PostmasterMessageBody
    {
        public string Content { get; set; } = string.Empty;

        public string? Metadata { get; set; }
    }

    private sealed class OutboundMetadata
    {
        public string MessageType { get; set; } = string.Empty;

        public string? CorrelationId { get; set; }
    }
}
