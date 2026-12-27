using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;

namespace ERP.Host.Services.AiTools;

/// <summary>
/// The AI tool permission service (TDS v3.0 sections 9.1 and 9.2,
/// milestone M24 part 4): the tool surface is the intersection of the
/// registry with the caller's per-plugin policies (M9): a user who
/// does not hold the tool's Plugin-{module} policy does not see the
/// tool in their list, and an invoke is an authorization failure.
/// Tools never check their own permissions; this service is the one
/// gate.
/// </summary>
public sealed class AiToolPermissionService
{
    private readonly AiToolRegistry _registry;
    private readonly IAuthorizationService _authorization;

    public AiToolPermissionService(AiToolRegistry registry, IAuthorizationService authorization)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
    }

    /// <summary>
    /// Lists the tools the caller may invoke: the registry intersected
    /// with the caller's authorized plugin policies.
    /// </summary>
    public async Task<IReadOnlyList<AiToolDefinition>> ListAuthorizedToolsAsync(
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);

        var authorized = new List<AiToolDefinition>();
        foreach (var tool in _registry.Tools)
        {
            // The authorization result is cached per policy by the
            // default authorization service; the loop stays cheap.
            var decision = await _authorization.AuthorizeAsync(user, resource: null, tool.PolicyName);
            if (decision.Succeeded)
            {
                authorized.Add(tool);
            }
        }

        return authorized;
    }

    /// <summary>
    /// Asserts the caller may invoke the tool.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The caller does not hold the tool's plugin policy.</exception>
    public async Task EnsureAuthorizedAsync(
        ClaimsPrincipal user,
        AiToolDefinition tool,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(tool);

        var decision = await _authorization.AuthorizeAsync(user, resource: null, tool.PolicyName);
        if (!decision.Succeeded)
        {
            throw new UnauthorizedAccessException(
                $"the AI tool '{tool.ToolName}' requires the '{tool.PolicyName}' policy.");
        }
    }
}
