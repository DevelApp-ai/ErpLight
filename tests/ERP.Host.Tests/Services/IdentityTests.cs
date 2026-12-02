using System.Security.Claims;
using ERP.Host.Services.Identity;
using ERP.SharedKernel.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ERP.Host.Tests.Services;

/// <summary>
/// Milestone M3 (issue #15): Zitadel roles claims transformation and the
/// dual-scheme authentication wiring (LocalJwt default, ZitadelJwt when
/// Zitadel:Authority is configured).
/// </summary>
public class IdentityTests
{
    private const string RolesJson = """{"Administrator":{"orgId":"123"},"Manager":{"orgId":"123"}}""";

    [Fact]
    public void ExtractRoleKeys_returns_json_object_keys()
    {
        var roles = ZitadelRolesClaimsTransformation.ExtractRoleKeys(RolesJson).ToList();

        Assert.Equal(new[] { "Administrator", "Manager" }, roles);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json at all")]
    [InlineData("42")]
    [InlineData("[\"Administrator\"]")]
    public void ExtractRoleKeys_tolerates_malformed_or_non_object_input(string? raw)
    {
        Assert.Empty(ZitadelRolesClaimsTransformation.ExtractRoleKeys(raw));
    }

    [Fact]
    public async Task TransformAsync_flattens_zitadel_roles_claim_into_role_claims()
    {
        var identity = new ClaimsIdentity(new[]
        {
            new Claim("sub", "user-1"),
            new Claim(ZitadelRolesClaimsTransformation.RolesClaimType, RolesJson)
        }, authenticationType: "ZitadelJwt");
        var principal = new ClaimsPrincipal(identity);
        var transformation = new ZitadelRolesClaimsTransformation();

        var transformed = await transformation.TransformAsync(principal);

        var roleClaims = transformed.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
        Assert.Equal(new[] { "Administrator", "Manager" }, roleClaims);
    }

    [Fact]
    public async Task TransformAsync_is_idempotent_when_role_claims_already_present()
    {
        var identity = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Role, "Admin"),
            new Claim(ZitadelRolesClaimsTransformation.RolesClaimType, RolesJson)
        }, authenticationType: "ZitadelJwt");
        var principal = new ClaimsPrincipal(identity);
        var transformation = new ZitadelRolesClaimsTransformation();

        var transformed = await transformation.TransformAsync(principal);

        Assert.Single(transformed.FindAll(ClaimTypes.Role));
    }

    [Fact]
    public async Task TransformAsync_leaves_unauthenticated_principal_unchanged()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity()); // no auth type => not authenticated
        var transformation = new ZitadelRolesClaimsTransformation();

        var transformed = await transformation.TransformAsync(principal);

        Assert.Empty(transformed.FindAll(ClaimTypes.Role));
    }

    [Fact]
    public void Default_scheme_is_LocalJwt_when_zitadel_not_configured()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>())
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddErpLightAuthentication(configuration, _ => { });

        using var provider = services.BuildServiceProvider();
        var authOptions = provider.GetRequiredService<IOptions<AuthenticationOptions>>().Value;

        Assert.Equal(ErpLightAuthentication.LocalJwtScheme, authOptions.DefaultScheme);
        // ASP.NET always registers a NoopClaimsTransformation; what matters is that
        // the Zitadel roles transformation is NOT registered without an authority.
        var transformations = provider.GetServices<IClaimsTransformation>();
        Assert.DoesNotContain(transformations, t => t is ZitadelRolesClaimsTransformation);
    }

    [Fact]
    public void Default_scheme_is_ZitadelJwt_and_transformation_registered_when_configured()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Zitadel:Authority"] = "https://login.erplight.org",
                ["Zitadel:InClusterAddress"] = "http://zitadel.erplight-security.svc.cluster.local:8080",
                ["Zitadel:ApiAudience"] = "erplight"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddErpLightAuthentication(configuration, _ => { });

        using var provider = services.BuildServiceProvider();
        var authOptions = provider.GetRequiredService<IOptions<AuthenticationOptions>>().Value;

        Assert.Equal(ErpLightAuthentication.ZitadelJwtScheme, authOptions.DefaultScheme);
        Assert.IsType<ZitadelRolesClaimsTransformation>(provider.GetService<IClaimsTransformation>());

        var zitadel = configuration.GetSection(ZitadelOptions.SectionName).Get<ZitadelOptions>();
        Assert.NotNull(zitadel);
        Assert.True(zitadel!.IsConfigured);
    }

    [Fact]
    public async Task RequireManager_policy_passes_with_transformed_role_and_fails_without()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(options =>
        {
            options.AddPolicy("RequireAdmin", policy => policy.RequireRole("Admin"));
            options.AddPolicy("RequireManager", policy => policy.RequireRole("Admin", "Manager"));
        });
        using var provider = services.BuildServiceProvider();
        var authorization = provider.GetRequiredService<IAuthorizationService>();

        var managerIdentity = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Role, "Manager")
        }, authenticationType: "ZitadelJwt");

        var managerResult = await authorization.AuthorizeAsync(
            new ClaimsPrincipal(managerIdentity), "RequireManager");
        Assert.True(managerResult.Succeeded);

        var anonymousResult = await authorization.AuthorizeAsync(
            new ClaimsPrincipal(new ClaimsIdentity()), "RequireManager");
        Assert.False(anonymousResult.Succeeded);
    }
}
