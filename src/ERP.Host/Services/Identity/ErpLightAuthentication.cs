using ERP.SharedKernel.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ERP.Host.Services.Identity;

/// <summary>
/// Authentication wiring for ErpLight (TDS v2.0 §4.2, milestone M3).
///
/// Two JWT schemes coexist:
///  - <see cref="LocalJwtScheme"/> ("LocalJwt"): the original local development
///    JWT (config section "Jwt"), always registered.
///  - <see cref="ZitadelJwtScheme"/> ("ZitadelJwt"): validates Zitadel-issued
///    tokens against Zitadel's own OIDC discovery document + JWKS (fetched via
///    the in-cluster address when configured, so no traffic leaves the cluster).
///    Registered only when Zitadel:Authority is set; the urn:zitadel:iam:org:project:roles
///    claim is flattened into role claims by <see cref="ZitadelRolesClaimsTransformation"/>.
///
/// The default scheme is ZitadelJwt when Zitadel is configured, otherwise LocalJwt.
/// The existing RequireAdmin/RequireManager policies are role-based and work with
/// both schemes once roles are present as claims.
/// </summary>
public static class ErpLightAuthentication
{
    /// <summary>Local development JWT scheme (config section "Jwt").</summary>
    public const string LocalJwtScheme = "LocalJwt";

    /// <summary>Zitadel-issued JWT scheme (CloudSphereAcademy name, "ZitadelJwt").</summary>
    public const string ZitadelJwtScheme = "ZitadelJwt";

    /// <summary>
    /// Registers both JWT schemes and picks the default: ZitadelJwt when
    /// Zitadel:Authority is configured, LocalJwt otherwise. Also registers the
    /// roles claims transformation when Zitadel is configured.
    /// </summary>
    public static IServiceCollection AddErpLightAuthentication(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<JwtBearerOptions> configureLocalJwt)
    {
        var zitadel = configuration.GetSection(ZitadelOptions.SectionName).Get<ZitadelOptions>()
            ?? new ZitadelOptions();

        services.AddAuthentication(options =>
        {
            var defaultScheme = zitadel.IsConfigured ? ZitadelJwtScheme : LocalJwtScheme;
            options.DefaultScheme = defaultScheme;
            options.DefaultAuthenticateScheme = defaultScheme;
            options.DefaultChallengeScheme = defaultScheme;
        })
        .AddJwtBearer(LocalJwtScheme, configureLocalJwt);

        if (zitadel.IsConfigured)
        {
            var metadataBase = (!string.IsNullOrWhiteSpace(zitadel.InClusterAddress)
                ? zitadel.InClusterAddress
                : zitadel.Authority).TrimEnd('/');

            services.AddAuthentication().AddJwtBearer(ZitadelJwtScheme, bearerOptions =>
            {
                bearerOptions.MetadataAddress = metadataBase + "/.well-known/openid-configuration";
                bearerOptions.TokenValidationParameters.ValidIssuer = zitadel.Authority.TrimEnd('/');
                bearerOptions.TokenValidationParameters.NameClaimType = "sub";

                // Audience hardening: when an API audience (the Zitadel project id)
                // is configured, tokens minted for other audiences are rejected;
                // without one, audience validation is skipped (same-issuer tokens pass).
                if (!string.IsNullOrWhiteSpace(zitadel.ApiAudience))
                {
                    bearerOptions.TokenValidationParameters.ValidateAudience = true;
                    bearerOptions.TokenValidationParameters.ValidAudience = zitadel.ApiAudience;
                }
                else
                {
                    bearerOptions.TokenValidationParameters.ValidateAudience = false;
                }
            });

            // Flatten urn:zitadel:iam:org:project:roles into role claims once per
            // request, before authorization policies evaluate.
            services.AddSingleton<IClaimsTransformation, ZitadelRolesClaimsTransformation>();
        }

        return services;
    }
}
