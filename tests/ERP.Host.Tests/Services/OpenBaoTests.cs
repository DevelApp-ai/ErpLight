using System.Net;
using System.Text;
using ERP.Host.Services.OpenBao;
using ERP.SharedKernel.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Milestone M3 (issue #15): OpenBao placeholder filling and the Kubernetes-auth
/// KV v2 client (login + read, header handling, fail-fast errors).
/// </summary>
public class OpenBaoTests
{
    [Fact]
    public void FillPlaceholders_replaces_all_tokens()
    {
        var values = new Dictionary<string, string>
        {
            ["db-password"] = "s3cret",
            ["db-user"] = "erplight"
        };

        var result = OpenBaoSecrets.FillPlaceholders(
            "Server=postgres;User Id={db-user};Password={db-password};Database=erplight", values);

        Assert.Equal("Server=postgres;User Id=erplight;Password=s3cret;Database=erplight", result);
    }

    [Fact]
    public void FillPlaceholders_throws_and_lists_missing_keys()
    {
        var values = new Dictionary<string, string> { ["db-user"] = "erplight" };

        var ex = Assert.Throws<OpenBaoException>(() =>
            OpenBaoSecrets.FillPlaceholders("Password={db-password};User={db-user}", values));

        Assert.Contains("{db-password}", ex.Message);
        Assert.DoesNotContain("{db-user}", ex.Message);
    }

    [Fact]
    public void FillPlaceholders_leaves_template_without_tokens_unchanged()
    {
        var result = OpenBaoSecrets.FillPlaceholders("Server=(localdb)\\SQLEXPRESS", new Dictionary<string, string>());

        Assert.Equal("Server=(localdb)\\SQLEXPRESS", result);
    }

    private static OpenBaoOptions CreateOptions(string tokenPath, string address = "http://openbao:8200") => new()
    {
        Enabled = true,
        Address = address,
        KubernetesAuthRole = "erplight-host",
        KubernetesAuthTokenPath = tokenPath,
        KvMount = "secret",
        PathPrefix = "erplight"
    };

    [Fact]
    public async Task ReadKvSecretAsync_logs_in_via_kubernetes_auth_and_reads_kv2()
    {
        var tokenFile = Path.Combine(Path.GetTempPath(), "sa-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(tokenFile, "sa-jwt-token");
        var requests = new List<(HttpMethod Method, string Url, string? TokenHeader, string Body)>();
        var handler = new FakeHandler((method, url, req) =>
        {
            var body = req.Content == null ? "" : req.Content.ReadAsStringAsync().Result;
            requests.Add((method, url, req.Headers.TryGetValues("X-Vault-Token", out var t) ? t.First() : null, body));
            if (url.EndsWith("/v1/auth/kubernetes/login"))
            {
                return (HttpStatusCode.OK, """{"auth":{"client_token":"client-tok-123"}}""");
            }
            return (HttpStatusCode.OK, """{"data":{"data":{"db-password":"s3cret","db-user":"erplight"}}}""");
        });

        var client = new OpenBaoClient(new HttpClient(handler), CreateOptions(tokenFile), NullLogger<OpenBaoClient>.Instance);

        var secret = await client.ReadKvSecretAsync("erplight/host/db");

        Assert.Equal("s3cret", secret["db-password"]);
        Assert.Equal("erplight", secret["db-user"]);
        Assert.Equal(2, requests.Count);
        Assert.Equal(HttpMethod.Post, requests[0].Method);
        Assert.Contains("\"role\":\"erplight-host\"", requests[0].Body.Replace(" ", ""));
        Assert.Contains("sa-jwt-token", requests[0].Body);
        Assert.Equal(HttpMethod.Get, requests[1].Method);
        Assert.Equal("http://openbao:8200/v1/secret/data/erplight/host/db", requests[1].Url);
        Assert.Equal("client-tok-123", requests[1].TokenHeader);

        File.Delete(tokenFile);
    }

    [Fact]
    public async Task ReadKvSecretAsync_strips_leading_mount_segment_from_path()
    {
        var tokenFile = Path.Combine(Path.GetTempPath(), "sa-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(tokenFile, "sa-jwt-token");
        string? requestedUrl = null;
        var handler = new FakeHandler((method, url, req) =>
        {
            if (url.EndsWith("/v1/auth/kubernetes/login"))
            {
                return (HttpStatusCode.OK, """{"auth":{"client_token":"tok"}}""");
            }
            requestedUrl = url;
            return (HttpStatusCode.OK, """{"data":{"data":{}}}""");
        });

        var client = new OpenBaoClient(new HttpClient(handler), CreateOptions(tokenFile), NullLogger<OpenBaoClient>.Instance);

        await client.ReadKvSecretAsync("secret/erplight/host/db");

        Assert.Equal("http://openbao:8200/v1/secret/data/erplight/host/db", requestedUrl);
        File.Delete(tokenFile);
    }

    [Fact]
    public async Task ReadKvSecretAsync_throws_OpenBaoException_when_login_fails()
    {
        var tokenFile = Path.Combine(Path.GetTempPath(), "sa-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(tokenFile, "sa-jwt-token");
        var handler = new FakeHandler((_, _, _) => (HttpStatusCode.InternalServerError, "boom"));

        var client = new OpenBaoClient(new HttpClient(handler), CreateOptions(tokenFile), NullLogger<OpenBaoClient>.Instance);

        await Assert.ThrowsAsync<OpenBaoException>(() => client.ReadKvSecretAsync("erplight/host/db"));
        File.Delete(tokenFile);
    }

    [Fact]
    public async Task ReadKvSecretAsync_throws_when_service_account_token_missing()
    {
        var handler = new FakeHandler((_, _, _) => (HttpStatusCode.OK, "{}"));
        var options = CreateOptions(Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid().ToString("N")));
        var client = new OpenBaoClient(new HttpClient(handler), options, NullLogger<OpenBaoClient>.Instance);

        await Assert.ThrowsAsync<OpenBaoException>(() => client.ReadKvSecretAsync("erplight/host/db"));
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpMethod, string, HttpRequestMessage, (HttpStatusCode Status, string Body)> _responder;

        public FakeHandler(Func<HttpMethod, string, HttpRequestMessage, (HttpStatusCode, string)> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, body) = _responder(request.Method, request.RequestUri!.ToString(), request);
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
