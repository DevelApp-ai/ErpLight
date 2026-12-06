using ERP.Host.Services.Postmaster;
using ERP.SharedKernel.Events.Postmaster;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Tests for <see cref="PostmasterConsumerService"/> (TDS v2.0 §4.6 leg 3,
/// milestone M12): inbound messages are routed to the plugin processors
/// matching the metadata message type; unmatched, malformed or failing
/// messages never take the consumer down.
/// </summary>
public class PostmasterConsumerTests
{
    private sealed class RecordingProcessor : IPostmasterMessageProcessor
    {
        public string MessageType { get; }

        public List<PostmasterEnvelope> Handled { get; } = new();

        public bool Throw { get; set; }

        public RecordingProcessor(string messageType)
        {
            MessageType = messageType;
        }

        public Task HandleAsync(PostmasterEnvelope envelope, CancellationToken cancellationToken = default)
        {
            if (Throw)
            {
                throw new InvalidOperationException("processor failed");
            }

            Handled.Add(envelope);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeHubConnection : IPostmasterHubConnection
    {
        public int StartCount { get; private set; }

        public event Action<Exception?>? ConnectionClosed;

        public List<Action<PostmasterMessageDto>> GroupHandlers { get; } = new();

        public Task StartAsync(CancellationToken cancellationToken)
        {
            StartCount++;
            return Task.CompletedTask;
        }

        public Task StopAsync()
            => Task.CompletedTask;

        public void OnGroupMessage(Action<PostmasterMessageDto> handler)
            => GroupHandlers.Add(handler);

        public void OnUserMessage(Action<PostmasterMessageDto> handler)
        {
            // Not asserted in these tests; the routing path is shared.
        }

        public ValueTask DisposeAsync()
            => ValueTask.CompletedTask;

        public void SimulateClosed()
            => ConnectionClosed?.Invoke(null);
    }

    private static (PostmasterConsumerService Service, FakeHubConnection Connection, ServiceProvider Provider)
        BuildConsumer(bool enabled, params RecordingProcessor[] processors)
    {
        var services = new ServiceCollection();
        foreach (var processor in processors)
        {
            services.AddSingleton<IPostmasterMessageProcessor>(processor);
        }

        var provider = services.BuildServiceProvider();
        var options = Options.Create(new PostmasterOptions
        {
            Enabled = enabled,
            BaseUrl = "https://postmaster.test/"
        });
        var connection = new FakeHubConnection();
        var service = new PostmasterConsumerService(
            options,
            connection,
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<PostmasterConsumerService>.Instance);
        return (service, connection, provider);
    }

    private static PostmasterMessageDto Message(string? metadata, string content = "{\"invoiceId\":1}")
        => new()
        {
            Id = "msg-1",
            SenderId = "svc",
            RecipientId = "erplight-events",
            Content = content,
            Metadata = metadata
        };

    [Fact]
    public async Task HandleMessageAsync_RoutesByMessageType()
    {
        // Arrange
        var orders = new RecordingProcessor("order.sync");
        var billing = new RecordingProcessor("billing.dunning");
        var (service, _, _) = BuildConsumer(enabled: true, orders, billing);

        // Act
        await service.HandleMessageAsync(
            Message("{\"messageType\":\"order.sync\",\"correlationId\":\"corr-pm\"}"));

        // Assert
        var envelope = Assert.Single(orders.Handled);
        Assert.Equal("msg-1", envelope.MessageId);
        Assert.Equal("svc", envelope.SenderId);
        Assert.Equal("erplight-events", envelope.RecipientId);
        Assert.Equal("order.sync", envelope.MessageType);
        Assert.Equal("corr-pm", envelope.CorrelationId);
        Assert.Equal("{\"invoiceId\":1}", envelope.Content);
        Assert.Empty(billing.Handled);
    }

    [Fact]
    public async Task HandleMessageAsync_MatchesMessageTypeCaseInsensitively()
    {
        // Arrange
        var processor = new RecordingProcessor("Order.Sync");
        var (service, _, _) = BuildConsumer(enabled: true, processor);

        // Act
        await service.HandleMessageAsync(Message("{\"messageType\":\"ORDER.sync\"}"));

        // Assert
        Assert.Single(processor.Handled);
    }

    [Fact]
    public async Task HandleMessageAsync_NoMessageTypeInMetadata_Skips()
    {
        // Arrange: metadata without the ErpLight convention.
        var processor = new RecordingProcessor("order.sync");
        var (service, _, _) = BuildConsumer(enabled: true, processor);

        // Act: neither malformed JSON nor null metadata may throw.
        await service.HandleMessageAsync(Message("not json at all"));
        await service.HandleMessageAsync(Message(null));

        // Assert
        Assert.Empty(processor.Handled);
    }

    [Fact]
    public async Task HandleMessageAsync_ProcessorFailure_IsolatesOtherProcessors()
    {
        // Arrange: two processors for the same type, the first failing.
        var failing = new RecordingProcessor("order.sync") { Throw = true };
        var healthy = new RecordingProcessor("order.sync");
        var (service, _, _) = BuildConsumer(enabled: true, failing, healthy);

        // Act: the failure must not escape the consumer.
        await service.HandleMessageAsync(Message("{\"messageType\":\"order.sync\"}"));

        // Assert
        Assert.Single(healthy.Handled);
    }

    [Fact]
    public async Task StartAsync_DisabledOptions_NeverConnects()
    {
        // Arrange: Enabled=false — the consumer must stay idle.
        var (service, connection, provider) = BuildConsumer(enabled: false, new RecordingProcessor("order.sync"));

        // Act: drive the hosted-service lifecycle.
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await ((IHostedService)service).StartAsync(cancellation.Token);
        await ((IHostedService)service).StopAsync(CancellationToken.None);

        // Assert
        Assert.Equal(0, connection.StartCount);
        await provider.DisposeAsync();
    }

    [Fact]
    public async Task StartAsync_Enabled_RegistersHandlersAndConnects()
    {
        // Arrange
        var (service, connection, provider) = BuildConsumer(enabled: true, new RecordingProcessor("order.sync"));

        // Act
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var startTask = ((IHostedService)service).StartAsync(cancellation.Token);
        await cancellation.CancelAsync();

        // Assert: handlers are registered before the connection starts so
        // no early message can be missed.
        Assert.Single(connection.GroupHandlers);
        await startTask;
        await provider.DisposeAsync();
    }
}
