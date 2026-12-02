namespace ERP.Host.Services.OpenBao;

/// <summary>
/// Read-only client for the OpenBao secrets store (TDS v2.0 §4.2, milestone M3).
///
/// Lifecycle: a workload starts, logs in to OpenBao with its own Kubernetes
/// service-account JWT, reads the secrets its policy allows, and applies them
/// to its configuration. Nothing sensitive lives in appsettings, environment
/// variables, or CI variables. Pattern follows CloudSphereAcademy
/// (CloudSphere.Secrets IOpenBaoClient).
/// </summary>
public interface IOpenBaoClient
{
    /// <summary>
    /// Reads a KV v2 secret from the configured mount. The KV v2 API path
    /// (/v1/{KvMount}/data/{path}) is built by the client; a leading mount
    /// segment in <paramref name="path"/> is accepted and stripped.
    /// </summary>
    /// <param name="path">Path relative to the KV v2 mount, e.g. "erplight/host/db".</param>
    /// <returns>The secret's key/value pairs (empty dictionary for an empty secret).</returns>
    Task<IReadOnlyDictionary<string, string>> ReadKvSecretAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>Thrown when OpenBao authentication or a secret read fails.</summary>
public class OpenBaoException : Exception
{
    public OpenBaoException(string message) : base(message) { }
    public OpenBaoException(string message, Exception innerException) : base(message, innerException) { }
}
