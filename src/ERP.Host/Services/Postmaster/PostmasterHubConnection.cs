using Microsoft.AspNetCore.SignalR.Client;

namespace ERP.Host.Services.Postmaster;

/// <summary>
/// The Postmaster message shape as delivered by the SignalR hub
/// (camelCase binding of Postmaster's Message class). Sender/recipient
/// types arrive as the JSON numbers of Postmaster's SenderType/
/// RecipientType enums; routing only depends on the identities.
/// </summary>
public sealed class PostmasterMessageDto
{
    /// <summary>Gets or sets the message id.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the message content (JSON by convention).</summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>Gets or sets the sender identity.</summary>
    public string SenderId { get; set; } = string.Empty;

    /// <summary>Gets or sets the sender type (JSON number).</summary>
    public int SenderType { get; set; }

    /// <summary>Gets or sets the recipient identity (user or group).</summary>
    public string RecipientId { get; set; } = string.Empty;

    /// <summary>Gets or sets the recipient type (JSON number).</summary>
    public int RecipientType { get; set; }

    /// <summary>Gets or sets the message timestamp (UTC).</summary>
    public DateTime Timestamp { get; set; }

    /// <summary>Gets or sets a value indicating whether the message was read.</summary>
    public bool IsRead { get; set; }

    /// <summary>Gets or sets the message metadata (JSON by convention).</summary>
    public string? Metadata { get; set; }
}

/// <summary>
/// Seam over the SignalR hub connection (M12): the consumer service
/// depends on this interface so tests can drive message routing without a
/// live Postmaster instance. The real implementation connects to the
/// configured hub with the service bearer token.
/// </summary>
public interface IPostmasterHubConnection : IAsyncDisposable
{
    /// <summary>
    /// Raised when the hub connection has closed (drop or give-up); the
    /// consumer restarts it.
    /// </summary>
    event Action<Exception?>? ConnectionClosed;

    /// <summary>
    /// Starts the hub connection.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task representing the start operation.</returns>
    Task StartAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Stops the hub connection.
    /// </summary>
    /// <returns>A task representing the stop operation.</returns>
    Task StopAsync();

    /// <summary>
    /// Registers the handler for group messages (ReceiveGroupMessage).
    /// </summary>
    /// <param name="handler">The message handler.</param>
    void OnGroupMessage(Action<PostmasterMessageDto> handler);

    /// <summary>
    /// Registers the handler for user messages (ReceiveMessage).
    /// </summary>
    /// <param name="handler">The message handler.</param>
    void OnUserMessage(Action<PostmasterMessageDto> handler);
}

/// <summary>
/// SignalR implementation of <see cref="IPostmasterHubConnection"/> over
/// Postmaster's MessageHub (M10 fan-out client events). Connection
/// lifecycle seam: intentionally untested like other network-bound seams;
/// message routing is covered through the consumer's public
/// HandleMessageAsync.
/// </summary>
public sealed class SignalRPostmasterHubConnection : IPostmasterHubConnection
{
    private readonly HubConnection _connection;

    /// <summary>
    /// Initializes a new instance of the
    /// <see cref="SignalRPostmasterHubConnection"/> class.
    /// </summary>
    /// <param name="options">The Postmaster options.</param>
    public SignalRPostmasterHubConnection(PostmasterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var url = options.BaseUrl.TrimEnd('/') + options.HubPath;
        _connection = new HubConnectionBuilder()
            .WithUrl(url, http =>
            {
                http.AccessTokenProvider = () =>
                    Task.FromResult<string?>(
                        string.IsNullOrEmpty(options.BearerToken) ? null : options.BearerToken);
            })
            .WithAutomaticReconnect()
            .Build();

        _connection.Closed += ex =>
        {
            ConnectionClosed?.Invoke(ex);
            return Task.CompletedTask;
        };
    }

    /// <inheritdoc />
    public event Action<Exception?>? ConnectionClosed;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
        => _connection.StartAsync(cancellationToken);

    /// <inheritdoc />
    public Task StopAsync()
        => _connection.StopAsync();

    /// <inheritdoc />
    public void OnGroupMessage(Action<PostmasterMessageDto> handler)
        => _connection.On("ReceiveGroupMessage", handler);

    /// <inheritdoc />
    public void OnUserMessage(Action<PostmasterMessageDto> handler)
        => _connection.On("ReceiveMessage", handler);

    /// <inheritdoc />
    public ValueTask DisposeAsync()
        => _connection.DisposeAsync();
}
