using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using DevelApp.RuntimePluggableClassFactory;
using DevelApp.Utility.Model;
using ERP.Host.Services;
using ERP.SharedKernel.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Tests for the plugin API surface (TDS v2.0 §4.1/R3, milestone M9, issue
/// #21): the <see cref="IEndpointContributor"/> capability, per-plugin
/// authorization policies, the JSON Schema endpoint (R9) and the merged
/// OpenAPI document. The fake plugin is injected by replacing the plugin
/// manager singleton, mirroring how WebApplicationFactory tests override
/// host state.
/// </summary>
public class PluginApiTests
{
    private const string TestJwtKey = "m9-plugin-api-test-signing-key-0123456789abcdef";
    private const string TestIssuer = "https://m9-test.erplight.local";

    private sealed class ApiTestPluginModule : IPluginModule, IEndpointContributor
    {
        public IdentifierString Name => "ApiTestPlugin";
        public NamespaceString Module => "ErpLightTests";
        public string? Description => "Test plugin for the M9 API surface";
        public SemanticVersionNumber Version => new SemanticVersionNumber(1, 0, 0);
        public string ModuleId => "apitest";
        public string DisplayName => "API Test Plugin";

        public void ConfigureServices(IServiceCollection services) { }
        public void Configure(IApplicationBuilder app) { }
        public Task InitializeAsync(IServiceProvider serviceProvider) => Task.CompletedTask;
        public Task ShutdownAsync() => Task.CompletedTask;
        public Task<HealthStatus> CheckHealthAsync() => Task.FromResult(HealthStatus.Healthy);

        public void MapEndpoints(IEndpointRouteBuilder endpoints)
        {
            endpoints.MapGet("/hello", () => "hello from apitest");
        }
    }

    private sealed class TestSchemaProvider : ISchemaProvider
    {
        public string Module => "apitest";
        public string GetSchema() => "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\"}";
    }

    private sealed class FakePluginManager : PluginManager
    {
        private readonly IReadOnlyList<IPluginModule> _plugins;

        public FakePluginManager(IReadOnlyList<IPluginModule> plugins)
            : base(
                NullLogger<PluginManager>.Instance,
                new ServiceCollection().BuildServiceProvider(),
                new ConfigurationBuilder().Build())
        {
            _plugins = plugins;
        }

        public override IReadOnlyList<IPluginModule> LoadedPlugins => _plugins;
    }

    private static WebApplicationFactory<Program> CreateFactory()
        => new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Jwt:Key"] = TestJwtKey,
                    ["Jwt:Issuer"] = TestIssuer,
                    ["Jwt:Audience"] = TestIssuer
                });
            });
            host.ConfigureServices(services =>
            {
                services.RemoveAll<PluginManager>();
                services.AddSingleton<PluginManager>(new FakePluginManager(new[] { new ApiTestPluginModule() }));
                services.AddSingleton<ISchemaProvider>(new TestSchemaProvider());
            });
        });

    private static string CreateBearerToken()
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestJwtKey));
        var token = new JwtSecurityToken(
            issuer: TestIssuer,
            audience: TestIssuer,
            claims: new[] { new Claim(ClaimTypes.NameIdentifier, "m9-test-user") },
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    [Fact]
    public void AddPluginPolicies_RegistersAuthenticatedPolicyPerPlugin()
    {
        // Arrange
        var options = new AuthorizationOptions();

        // Act
        PluginApiMapper.AddPluginPolicies(options, new[] { new ApiTestPluginModule() });

        // Assert
        Assert.NotNull(options.GetPolicy("Plugin-apitest"));
        Assert.Null(options.GetPolicy("Plugin-unknown"));
    }

    [Fact]
    public async Task ContributedEndpoint_ReturnsContent_WhenAuthenticated()
    {
        // Arrange
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateBearerToken());

        // Act
        var response = await client.GetAsync("/api/apitest/hello");

        // Assert
        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal("hello from apitest", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ContributedEndpoint_RequiresAuthentication_WhenAnonymous()
    {
        // Arrange
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // Act
        var response = await client.GetAsync("/api/apitest/hello");

        // Assert: the per-plugin policy blocks anonymous callers.
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SchemaEndpoint_RequiresAuthentication_WhenAnonymous()
    {
        // Arrange
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // Act
        var response = await client.GetAsync("/api/apitest/schema");

        // Assert: 401 (not 404) proves the route exists and is protected (R9).
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task OpenApiDocument_IncludesContributedEndpoints()
    {
        // Arrange
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // Act
        var response = await client.GetAsync("/swagger/v1/swagger.json");

        // Assert: one merged document covers the contributed endpoints.
        Assert.True(response.IsSuccessStatusCode);
        var document = await response.Content.ReadAsStringAsync();
        Assert.Contains("/api/apitest/hello", document);
        Assert.Contains("/api/apitest/schema", document);
    }
}
