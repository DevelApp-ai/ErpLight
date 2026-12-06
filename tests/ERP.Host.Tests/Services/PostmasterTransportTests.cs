using System.Net;
using System.Text.Json;
using ERP.Host.Services.Postmaster;
using ERP.SharedKernel.Events;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Tests for <see cref="PostmasterTransport"/> (TDS v2.0 §4.6 leg 3,
/// milestone M12): dispatched integration events are POSTed to the
/// Postmaster group-notify route with bearer auth, the ErpLight metadata
/// convention and correlation propagation; failures throw so the outbox
/// retry takes over.
/// </summary>
public class PostmasterTransportTests
{
    private sealed class InvoiceIssuedTestEvent : IntegrationEvent
    {
        public string InvoiceNumber { get; init; } = string.Empty;
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = new();

        public HttpStatusCode ResponseStatusCode { get; set; } = HttpStatusCode.Accepted;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request, body));
            return new HttpResponseMessage(ResponseStatusCode);
        }
    }

    private static (PostmasterTransport Transport, RecordingHandler Handler) CreateTransport(
        PostmasterOptions options)
    {
        var handler = new RecordingHandler();
        var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://postmaster.test/")
        };
        var transport = new PostmasterTransport(
            httpClient,
            Options.Create(options),
            NullLogger<PostmasterTransport>.Instance);
        return (transport, handler);
    }

    private static PostmasterOptions DefaultOptions()
        => new() { BaseUrl = "https://postmaster.test/", BearerToken = "svc-token", Group = "erplight-events" };

    [Fact]
    public async Task PublishAsync_PostsToGroupRouteWithBearerAndCorrelation()
    {
        // Arrange
        var (transport, handler) = CreateTransport(DefaultOptions());
        var integrationEvent = new InvoiceIssuedTestEvent
        {
            InvoiceNumber = "INV-77",
            CorrelationId = "corr-pm",
            SourceModule = "finance"
        };

        // Act
        await transport.PublishAsync(integrationEvent);

        // Assert
        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://postmaster.test/rt/notify/group/erplight-events", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("svc-token", request.Headers.Authorization.Parameter);
        Assert.Equal("corr-pm", request.Headers.GetValues("X-Correlation-ID").Single());

        // The message body carries the event JSON in Content and the
        // ErpLight metadata convention in Metadata.
        using var document = JsonDocument.Parse(body);
        var content = document.RootElement.GetProperty("content").GetString()!;
        using var contentDocument = JsonDocument.Parse(content);
        Assert.Equal("InvoiceIssuedTestEvent", contentDocument.RootElement.GetProperty("eventType").GetString());
        Assert.Equal("INV-77", contentDocument.RootElement.GetProperty("invoiceNumber").GetString());
        Assert.Equal("corr-pm", contentDocument.RootElement.GetProperty("correlationId").GetString());

        var metadata = document.RootElement.GetProperty("metadata").GetString()!;
        using var metadataDocument = JsonDocument.Parse(metadata);
        Assert.Equal("InvoiceIssuedTestEvent", metadataDocument.RootElement.GetProperty("messageType").GetString());
        Assert.Equal("corr-pm", metadataDocument.RootElement.GetProperty("correlationId").GetString());
    }

    [Fact]
    public async Task PublishAsync_NonSuccess_ThrowsForOutboxRetry()
    {
        // Arrange
        var (transport, handler) = CreateTransport(DefaultOptions());
        handler.ResponseStatusCode = HttpStatusCode.InternalServerError;

        // Act + Assert
        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => transport.PublishAsync(new InvoiceIssuedTestEvent()));
        Assert.Contains("500", exception.Message);
    }

    [Fact]
    public async Task PublishAsync_NoCorrelationId_OmitsHeaderButStillPublishes()
    {
        // Arrange
        var (transport, handler) = CreateTransport(DefaultOptions());
        var integrationEvent = new InvoiceIssuedTestEvent { InvoiceNumber = "INV-78" };

        // Act
        await transport.PublishAsync(integrationEvent);

        // Assert
        var (request, _) = Assert.Single(handler.Requests);
        Assert.False(request.Headers.Contains("X-Correlation-ID"));
    }

    [Fact]
    public async Task PublishAsync_EscapesGroupNames()
    {
        // Arrange: a group name with characters requiring escaping.
        var (transport, handler) = CreateTransport(new PostmasterOptions
        {
            BaseUrl = "https://postmaster.test/",
            BearerToken = "svc-token",
            Group = "erp light/events"
        });

        // Act
        await transport.PublishAsync(new InvoiceIssuedTestEvent());

        // Assert
        var (request, _) = Assert.Single(handler.Requests);
        // AbsoluteUri keeps the percent-encoding; Uri.ToString() unescapes
        // %20 back to a space.
        Assert.Equal(
            "https://postmaster.test/rt/notify/group/erp%20light%2Fevents",
            request.RequestUri!.AbsoluteUri);
    }
}
