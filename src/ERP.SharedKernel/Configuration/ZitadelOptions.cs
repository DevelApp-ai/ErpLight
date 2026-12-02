namespace ERP.SharedKernel.Configuration;

/// <summary>
/// Options bound from the "Zitadel" configuration section (TDS v2.0 §4.2, milestone M3).
/// Deliberately contains no secret material: client secrets and machine-user
/// tokens are injected at startup from OpenBao, never stored in appsettings.
/// Pattern follows CloudSphereAcademy (CloudSphere.Identity ZitadelOptions).
/// </summary>
public class ZitadelOptions
{
    /// <summary>Configuration section these options bind from.</summary>
    public const string SectionName = "Zitadel";

    /// <summary>
    /// Public issuer/authority URL, e.g. https://login.erplight.org.
    /// Empty locally, in which case Zitadel JWT validation is disabled and the
    /// host falls back to the local JWT scheme.
    /// </summary>
    public string Authority { get; set; } = "";

    /// <summary>
    /// In-cluster address used for metadata/API calls from inside Kubernetes,
    /// e.g. http://zitadel.erplight-security.svc.cluster.local:8080.
    /// Preferred over <see cref="Authority"/> for discovery when set, so no
    /// traffic leaves the cluster.
    /// </summary>
    public string InClusterAddress { get; set; } = "";

    /// <summary>
    /// Expected audience of incoming JWTs (the Zitadel project id used as API
    /// resource). Validated only when set; when empty, audience validation is
    /// skipped and tokens from the same issuer pass.
    /// </summary>
    public string ApiAudience { get; set; } = "";

    /// <summary>Zitadel project id whose roles the ERP maps onto policies.</summary>
    public string ProjectId { get; set; } = "";

    /// <summary>True when a Zitadel authority is configured and should be used.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Authority);
}
