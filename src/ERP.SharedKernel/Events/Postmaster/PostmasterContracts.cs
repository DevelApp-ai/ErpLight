namespace ERP.SharedKernel.Events.Postmaster;

/// <summary>
/// Inbound Postmaster message envelope (TDS v2.0 §4.6, milestone M12):
/// what the host hands to plugin message processors after receiving a
/// message on the Postmaster transport. Metadata convention (both
/// directions): a JSON object
/// <c>{"messageType":"...","correlationId":"..."}</c> carried in the
/// Postmaster message's <c>Metadata</c> field, with the raw JSON payload
/// in <c>Content</c>.
/// </summary>
public sealed class PostmasterEnvelope
{
    /// <summary>
    /// Gets the Postmaster message id.
    /// </summary>
    public string MessageId { get; init; } = string.Empty;

    /// <summary>
    /// Gets the sender identity (user or service) as reported by Postmaster.
    /// </summary>
    public string SenderId { get; init; } = string.Empty;

    /// <summary>
    /// Gets the recipient identity (user id or group name).
    /// </summary>
    public string RecipientId { get; init; } = string.Empty;

    /// <summary>
    /// Gets the message type discriminator from the message metadata, or
    /// null when the metadata carried no type.
    /// </summary>
    public string? MessageType { get; init; }

    /// <summary>
    /// Gets the correlation id from the message metadata, or null.
    /// </summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    /// Gets the raw message content (JSON by convention).
    /// </summary>
    public string Content { get; init; } = string.Empty;
}

/// <summary>
/// Processor for inbound Postmaster messages (TDS v2.0 §4.6, milestone
/// M12). Plugins implement this interface and register it via their
/// module's <c>ConfigureServices</c>; the host's Postmaster consumer routes
/// each inbound message to every processor whose
/// <see cref="MessageType"/> matches the message's type discriminator
/// (case-insensitive). Processors must be idempotent: delivery is
/// at-least-once.
/// </summary>
public interface IPostmasterMessageProcessor
{
    /// <summary>
    /// Gets the message type this processor handles.
    /// </summary>
    string MessageType { get; }

    /// <summary>
    /// Handles the inbound message.
    /// </summary>
    /// <param name="envelope">The message envelope.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task representing the handling operation.</returns>
    Task HandleAsync(PostmasterEnvelope envelope, CancellationToken cancellationToken = default);
}
