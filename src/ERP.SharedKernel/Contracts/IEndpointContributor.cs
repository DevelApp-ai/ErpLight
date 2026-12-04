using Microsoft.AspNetCore.Routing;

namespace ERP.SharedKernel.Contracts;

/// <summary>
/// Optional capability interface (TDS v2.0 §4.1, R3, milestone M9).
/// A plugin module implements this to contribute minimal-API endpoints to
/// the host's merged API surface. At startup the host calls
/// <see cref="MapEndpoints"/> once with a route group rooted at
/// /api/{module} that already requires the plugin's authorization policy
/// (Plugin-{module}, authenticated user), so every contributed endpoint is
/// authenticated by default; a contributor can layer finer-grained
/// requirements (e.g. RequireAdmin) onto individual endpoints. All
/// contributed endpoints appear in the host's merged OpenAPI document
/// served at GET /swagger/v1/swagger.json.
/// </summary>
public interface IEndpointContributor
{
    /// <summary>
    /// Maps the plugin's API endpoints. The given route builder is a group
    /// rooted at /api/{module}; endpoint patterns are relative to that
    /// root.
    /// </summary>
    /// <param name="endpoints">The route builder to map endpoints onto.</param>
    void MapEndpoints(IEndpointRouteBuilder endpoints);
}
