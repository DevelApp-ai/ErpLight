namespace ERP.Host.Services.Postmaster;

/// <summary>
/// Postmaster transport configuration (TDS v2.0 §4.6 leg 3, milestone
/// M12), bound from the "Postmaster" configuration section. The transport
/// is strictly opt-in: it stays off unless <see cref="Enabled"/> is true
/// and <see cref="BaseUrl"/> points at a Postmaster instance. The bearer
/// token must identify a service principal authorized for the
/// <c>RequireAuthenticatedUser</c> /rt endpoints and the MessageHub; set
/// it via environment or secret store in production (never commit a real
/// token).
/// </summary>
public class PostmasterOptions
{
    /// <summary>
    /// The configuration section name.
    /// </summary>
    public const string SectionName = "Postmaster";

    /// <summary>
    /// Gets or sets a value indicating whether the Postmaster transport
    /// (outbound publisher + inbound consumer) runs. Default false.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Gets or sets the Postmaster base URL (e.g. "https://postmaster.internal").
    /// </summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the SignalR hub path. Default "/hub".
    /// </summary>
    public string HubPath { get; set; } = "/hub";

    /// <summary>
    /// Gets or sets the bearer token for Postmaster authentication.
    /// </summary>
    public string BearerToken { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the group integration events are published to (the
    /// /rt/notify/group route). Default "erplight-events".
    /// </summary>
    public string Group { get; set; } = "erplight-events";

    /// <summary>
    /// Gets or sets the delay between hub reconnect attempts, in seconds.
    /// Default 30.
    /// </summary>
    public int ReconnectDelaySeconds { get; set; } = 30;

    /// <summary>
    /// Gets a value indicating whether the transport can run (enabled and
    /// a base URL configured).
    /// </summary>
    public bool IsConfigured => Enabled && !string.IsNullOrWhiteSpace(BaseUrl);
}
