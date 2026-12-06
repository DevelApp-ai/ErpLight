using System.Diagnostics;
using System.Text.Json;
using ERP.SharedKernel.Events.Postmaster;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ERP.Host.Services.Postmaster;

/// <summary>
/// Inbound Postmaster consumer (TDS v2.0 §4.6 leg 3, milestone M12): a
/// background service holding the SignalR hub connection open and routing
/// inbound Postmaster messages to plugin
/// <see cref="IPostmasterMessageProcessor"/>s by message type
/// (case-insensitive match on the metadata convention
/// <c>{"messageType":"...","correlationId":"..."}</c>). Routing is public
/// (<see cref="HandleMessageAsync"/>) so tests drive it deterministically;
/// the connect/reconnect loop is a thin seam over
/// <see cref="IPostmasterHubConnection"/>. Processor failures are logged
/// and isolated — one failing processor never stops the others.
/// </summary>
public class PostmasterConsumerService : BackgroundService
{
    private static readonly ActivitySource ActivitySource = new("DevelApp.ErpLight.Postmaster");
    private static readonly JsonSerializerOptions MetadataJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly PostmasterOptions _options;
    private readonly IPostmasterHubConnection _connection;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PostmasterConsumerService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PostmasterConsumerService"/>
    /// class.
    /// </summary>
    /// <param name="options">The Postmaster options.</param>
    /// <param name="connection">The hub connection seam.</param>
    /// <param name="scopeFactory">The scope factory (per-message scopes).</param>
    /// <param name="logger">The logger.</param>
    public PostmasterConsumerService(
        IOptions<PostmasterOptions> options,
        IPostmasterHubConnection connection,
        IServiceScopeFactory scopeFactory,
        ILogger<PostmasterConsumerService> logger)
    {
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.IsConfigured)
        {
            _logger.LogInformation("Postmaster: consumer disabled (Enabled=false or no BaseUrl), staying idle");
            return;
        }

        _connection.OnGroupMessage(message => _ = HandleMessageAsync(message));
        _connection.OnUserMessage(message => _ = HandleMessageAsync(message));

        var reconnectDelay = TimeSpan.FromSeconds(Math.Max(1, _options.ReconnectDelaySeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnClosed(Exception? ex)
            {
                _logger.LogWarning(ex, "Postmaster: hub connection closed, reconnecting in {Delay}s", reconnectDelay.TotalSeconds);
                closed.TrySetResult();
            }

            try
            {
                _connection.ConnectionClosed += OnClosed;
                await _connection.StartAsync(stoppingToken);
                _logger.LogInformation("Postmaster: hub connected, consuming messages");

                // Wait until the connection closes or the service stops.
                var stop = Task.Delay(Timeout.Infinite, stoppingToken);
                await Task.WhenAny(closed.Task, stop);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Postmaster: hub connection failed, retrying in {Delay}s", reconnectDelay.TotalSeconds);
            }
            finally
            {
                _connection.ConnectionClosed -= OnClosed;
            }

            try
            {
                await Task.Delay(reconnectDelay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        try
        {
            await _connection.StopAsync();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Postmaster: hub stop on shutdown failed");
        }
    }

    /// <summary>
    /// Routes one inbound Postmaster message to the matching processors.
    /// Public so tests (and future control endpoints) can drive routing
    /// deterministically without a live hub.
    /// </summary>
    /// <param name="message">The inbound message.</param>
    /// <returns>A task representing the routing operation.</returns>
    public async Task HandleMessageAsync(PostmasterMessageDto message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var (messageType, correlationId) = ParseMetadata(message.Metadata);
        var envelope = new PostmasterEnvelope
        {
            MessageId = message.Id,
            SenderId = message.SenderId,
            RecipientId = message.RecipientId,
            MessageType = messageType,
            CorrelationId = correlationId,
            Content = message.Content
        };

        if (string.IsNullOrEmpty(messageType))
        {
            _logger.LogDebug(
                "Postmaster: message {MessageId} carries no messageType in its metadata, skipping",
                message.Id);
            return;
        }

        using var activity = ActivitySource.StartActivity("DevelApp.ErpLight.Postmaster.Message");
        if (activity is not null)
        {
            activity.SetTag("pm.message.id", message.Id);
            if (!string.IsNullOrEmpty(correlationId))
            {
                activity.SetTag("pm.message.correlation_id", correlationId);
            }

            if (!string.IsNullOrEmpty(messageType))
            {
                activity.SetTag("pm.message.type", messageType);
            }
        }

        using var scope = _scopeFactory.CreateScope();
        var handled = 0;
        foreach (var processor in scope.ServiceProvider
                     .GetServices<IPostmasterMessageProcessor>()
                     .Where(p => string.Equals(p.MessageType, messageType, StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                await processor.HandleAsync(envelope);
                handled++;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex, "Postmaster: processor {Processor} failed for message {MessageId}",
                    processor.GetType().Name, message.Id);
            }
        }

        if (handled == 0)
        {
            _logger.LogDebug(
                "Postmaster: no processor registered for messageType {MessageType} (message {MessageId})",
                messageType, message.Id);
        }
        else
        {
            _logger.LogInformation(
                "Postmaster: message {MessageId} handled by {Count} processor(s)",
                message.Id, handled);
        }
    }

    private static (string? MessageType, string? CorrelationId) ParseMetadata(string? metadata)
    {
        if (string.IsNullOrWhiteSpace(metadata))
        {
            return (null, null);
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<InboundMetadata>(metadata, MetadataJsonOptions);
            return (parsed?.MessageType, parsed?.CorrelationId);
        }
        catch (JsonException)
        {
            // Metadata is a free-form field; anything that is not the
            // ErpLight convention simply carries no routing information.
            return (null, null);
        }
    }

    private sealed class InboundMetadata
    {
        public string? MessageType { get; set; }

        public string? CorrelationId { get; set; }
    }
}
