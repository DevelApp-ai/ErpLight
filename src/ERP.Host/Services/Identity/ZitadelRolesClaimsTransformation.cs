using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;

namespace ERP.Host.Services.Identity;

/// <summary>
/// Flattens Zitadel's project-roles claim into standard role claims
/// (TDS v2.0 §4.2, milestone M3). Ported from the CloudSphereAcademy pattern.
///
/// Zitadel issues the granted project roles as a single JSON claim,
/// urn:zitadel:iam:org:project:roles, shaped like
/// { "Administrator": { "orgId": "..." }, "Manager": { "orgId": "..." } }.
/// ASP.NET Core authorization expects one role claim per role, so this
/// transformation converts the JSON keys into ClaimTypes.Role claims, which the
/// host's RequireAdmin/RequireManager policies (RequireRole("Admin"/"Manager"))
/// then evaluate. Malformed JSON is tolerated (no roles rather than a failing
/// request).
/// </summary>
public class ZitadelRolesClaimsTransformation : IClaimsTransformation
{
    /// <summary>The Zitadel claim that carries the granted project roles as a JSON object keyed by role key.</summary>
    public const string RolesClaimType = "urn:zitadel:iam:org:project:roles";

    /// <summary>
    /// Extracts the role keys from a raw urn:zitadel:iam:org:project:roles claim
    /// value. Tolerates malformed or empty JSON by returning no roles.
    /// </summary>
    public static IEnumerable<string> ExtractRoleKeys(string? rawRolesClaim)
    {
        if (string.IsNullOrWhiteSpace(rawRolesClaim))
        {
            return Enumerable.Empty<string>();
        }

        try
        {
            using var document = JsonDocument.Parse(rawRolesClaim);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Enumerable.Empty<string>();
            }

            return document.RootElement
                .EnumerateObject()
                .Select(property => property.Name)
                .Where(role => !string.IsNullOrEmpty(role))
                .Distinct()
                .ToList();
        }
        catch (JsonException)
        {
            return Enumerable.Empty<string>();
        }
    }

    /// <inheritdoc/>
    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return Task.FromResult(principal!);
        }

        // Idempotence: if role claims are already present (this transformation ran
        // before, or another transformation added them), leave the principal unchanged.
        if (principal.FindFirst(ClaimTypes.Role) != null)
        {
            return Task.FromResult(principal);
        }

        var rawRoles = principal.FindFirst(RolesClaimType)?.Value;
        var roleKeys = ExtractRoleKeys(rawRoles).ToList();
        if (roleKeys.Count == 0)
        {
            return Task.FromResult(principal);
        }

        var identity = new ClaimsIdentity(authenticationType: principal.Identity!.AuthenticationType);
        foreach (var role in roleKeys)
        {
            identity.AddClaim(new Claim(ClaimTypes.Role, role));
        }

        // AddIdentity appends a supplementary identity carrying only the
        // flattened role claims to the existing principal.
        principal.AddIdentity(identity);
        return Task.FromResult(principal);
    }
}
