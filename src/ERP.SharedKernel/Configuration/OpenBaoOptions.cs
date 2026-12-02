namespace ERP.SharedKernel.Configuration;

/// <summary>
/// Options for the OpenBao secrets client, bound from the "OpenBao" configuration
/// section (TDS v2.0 §4.2, milestone M3). Contains no secret material: the workload's
/// identity is its Kubernetes service account, and the role name is not sensitive.
/// Pattern follows CloudSphereAcademy (CloudSphere.Secrets OpenBaoOptions).
/// </summary>
public class OpenBaoOptions
{
    /// <summary>Configuration section these options bind from.</summary>
    public const string SectionName = "OpenBao";

    /// <summary>
    /// Master switch. Disabled locally (the host then uses its appsettings values
    /// unchanged); enabled in the Kubernetes deployment via the
    /// OpenBao__Enabled environment variable. When enabled, failures to
    /// authenticate or read a required secret are fail-fast.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>OpenBao API address, e.g. http://openbao.erplight-security.svc.cluster.local:8200</summary>
    public string Address { get; set; } = "";

    /// <summary>
    /// Kubernetes auth role this workload logs in as. The role binds the workload's
    /// service account to its OpenBao policy: one role and one policy per workload.
    /// </summary>
    public string KubernetesAuthRole { get; set; } = "";

    /// <summary>
    /// Where the pod's projected service-account token is mounted. The default is
    /// the standard Kubernetes mount; tests point it at a temporary file.
    /// </summary>
    public string KubernetesAuthTokenPath { get; set; } =
        "/var/run/secrets/kubernetes.io/serviceaccount/token";

    /// <summary>KV v2 mount name, e.g. "secret" (paths are built as /v1/{KvMount}/data/{path}).</summary>
    public string KvMount { get; set; } = "secret";

    /// <summary>Prefix for this product's secrets, e.g. "erplight" (erplight/host/db, ...).</summary>
    public string PathPrefix { get; set; } = "erplight";
}
