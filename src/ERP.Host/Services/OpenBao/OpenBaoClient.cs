using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ERP.SharedKernel.Configuration;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.OpenBao;

/// <summary>
/// OpenBao client using Kubernetes auth: logs in with the pod's service-account
/// token and the configured role, then reads KV v2 secrets with the returned
/// client token. Fail-fast on any error when enabled (TDS v2.0 §4.2, milestone M3).
/// </summary>
public class OpenBaoClient : IOpenBaoClient
{
    private const string TokenHeader = "X-Vault-Token"; // OpenBao accepts the Vault-compatible header

    private readonly HttpClient _httpClient;
    private readonly OpenBaoOptions _options;
    private readonly ILogger<OpenBaoClient> _logger;
    private string? _clientToken;

    public OpenBaoClient(HttpClient httpClient, OpenBaoOptions options, ILogger<OpenBaoClient> logger)
    {
        _httpClient = httpClient;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<string, string>> ReadKvSecretAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.Address))
        {
            throw new OpenBaoException("OpenBao:Address is not configured");
        }

        var token = await LoginAsync(cancellationToken);
        var relativePath = path.TrimStart('/');
        var mount = _options.KvMount.Trim('/');
        if (relativePath.StartsWith(mount + "/", StringComparison.OrdinalIgnoreCase))
        {
            relativePath = relativePath[(mount.Length + 1)..];
        }

        var url = $"{_options.Address.TrimEnd('/')}/v1/{mount}/data/{relativePath}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add(TokenHeader, token);

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new OpenBaoException($"OpenBao read of '{relativePath}' failed with {(int)response.StatusCode}: {body}");
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (document.RootElement.TryGetProperty("data", out var data)
            && data.TryGetProperty("data", out var values)
            && values.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in values.EnumerateObject())
            {
                result[property.Name] = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString() ?? ""
                    : property.Value.ToString();
            }
        }

        _logger.LogDebug("OpenBao: read {KeyCount} key(s) from '{Path}'", result.Count, relativePath);
        return result;
    }

    /// <summary>
    /// Logs in to OpenBao via the Kubernetes auth method: POST /v1/auth/kubernetes/login
    /// with the configured role and the service-account JWT from the mounted token file.
    /// The client token is cached for the lifetime of this instance.
    /// </summary>
    private async Task<string> LoginAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(_clientToken))
        {
            return _clientToken;
        }

        if (string.IsNullOrWhiteSpace(_options.KubernetesAuthRole))
        {
            throw new OpenBaoException("OpenBao:KubernetesAuthRole is not configured");
        }
        if (!File.Exists(_options.KubernetesAuthTokenPath))
        {
            throw new OpenBaoException($"Service-account token not found at '{_options.KubernetesAuthTokenPath}'");
        }

        var jwt = await File.ReadAllTextAsync(_options.KubernetesAuthTokenPath, cancellationToken);
        var url = $"{_options.Address.TrimEnd('/')}/v1/auth/kubernetes/login";
        using var response = await _httpClient.PostAsJsonAsync(url,
            new { role = _options.KubernetesAuthRole, jwt }, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new OpenBaoException($"OpenBao kubernetes login failed with {(int)response.StatusCode}: {body}");
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        if (!document.RootElement.TryGetProperty("auth", out var auth)
            || !auth.TryGetProperty("client_token", out var tokenElement)
            || string.IsNullOrEmpty(tokenElement.GetString()))
        {
            throw new OpenBaoException("OpenBao kubernetes login returned no client_token");
        }

        _clientToken = tokenElement.GetString();
        _logger.LogInformation("OpenBao: logged in with Kubernetes auth role '{Role}'", _options.KubernetesAuthRole);
        return _clientToken;
    }
}
