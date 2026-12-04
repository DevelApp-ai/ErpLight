using ERP.SharedKernel.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ERP.Host.Services;

/// <summary>
/// Maps the plugin API surface (TDS v2.0 §4.1, R3, milestone M9):
/// minimal-API endpoints contributed by plugins implementing
/// <see cref="IEndpointContributor"/> and the JSON Schema endpoint for every
/// registered <see cref="ISchemaProvider"/> (R9). Each plugin's endpoints
/// are grouped under /api/{module} and require the per-plugin authorization
/// policy <c>Plugin-{module}</c> (authenticated user, registered by
/// <see cref="PluginAuthorizationSetup"/>). All contributed endpoints appear
/// in the merged OpenAPI document at GET /swagger/v1/swagger.json.
/// </summary>
public static class PluginApiMapper
{
    /// <summary>
    /// Prefix of the per-plugin authorization policy names.
    /// </summary>
    public const string PolicyNamePrefix = "Plugin-";

    /// <summary>
    /// Gets the authorization policy name for a plugin module id.
    /// </summary>
    /// <param name="moduleId">The plugin module id (case-sensitive).</param>
    /// <returns>The policy name Plugin-{moduleId}.</returns>
    public static string PolicyName(string moduleId) => $"{PolicyNamePrefix}{moduleId}";

    /// <summary>
    /// Registers the per-plugin authorization policy service. Called after
    /// the plugin manager singleton is registered; the policies themselves
    /// are added lazily when authorization options are first resolved, so
    /// the final plugin-manager registration (including test replacements)
    /// applies.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The service collection, for chaining.</returns>
    public static IServiceCollection AddPluginApiPolicies(this IServiceCollection services)
        => services.AddSingleton<IConfigureOptions<AuthorizationOptions>, PluginAuthorizationSetup>();

    /// <summary>
    /// Adds one authenticated-user policy per loaded plugin so every
    /// contributed endpoint is authenticated by default. A plugin can layer
    /// finer-grained requirements (e.g. RequireAdmin) on individual
    /// endpoints.
    /// </summary>
    /// <param name="options">The authorization options.</param>
    /// <param name="plugins">The loaded plugin modules.</param>
    public static void AddPluginPolicies(AuthorizationOptions options, IEnumerable<IPluginModule> plugins)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(plugins);

        foreach (var moduleId in plugins.Select(plugin => plugin.ModuleId).Distinct())
        {
            options.AddPolicy(PolicyName(moduleId), policy => policy.RequireAuthenticatedUser());
        }
    }

    /// <summary>
    /// Maps every loaded plugin's contributed endpoints under /api/{module}
    /// (requiring the plugin's policy) and GET /api/{module}/schema for
    /// every registered schema provider (authenticated; R9).
    /// </summary>
    /// <param name="endpoints">The host route builder.</param>
    /// <param name="plugins">The loaded plugin modules.</param>
    /// <param name="schemaProviders">The registered schema providers.</param>
    public static void MapPluginApis(
        IEndpointRouteBuilder endpoints,
        IEnumerable<IPluginModule> plugins,
        IEnumerable<ISchemaProvider> schemaProviders)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(schemaProviders);

        foreach (var plugin in plugins)
        {
            if (plugin is IEndpointContributor contributor)
            {
                var group = endpoints
                    .MapGroup($"/api/{plugin.ModuleId.ToLowerInvariant()}")
                    .RequireAuthorization(PolicyName(plugin.ModuleId));
                contributor.MapEndpoints(group);
            }
        }

        foreach (var schemaProvider in schemaProviders)
        {
            var routeModule = schemaProvider.Module.ToLowerInvariant();
            endpoints
                .MapGet(
                    $"/api/{routeModule}/schema",
                    () => Results.Text(schemaProvider.GetSchema(), "application/schema+json"))
                .RequireAuthorization();
        }
    }
}
