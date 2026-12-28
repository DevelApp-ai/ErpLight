using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ERP.Host.Services.AiTools;

/// <summary>
/// The AI tool surface endpoints (TDS v3.0 sections 9.1 to 9.3,
/// milestone M24 part 4): the per-user tool list and the tool invoke.
/// Both sit behind the authorization policy like every other API
/// surface, and the endpoints are only mapped while the knowledge
/// surface is enabled (org decision #111: the flag is off in CI and
/// test hosts). The invoke carries the tool's strict draft 2020-12
/// contract, validated server-side (M15), and the caller's plugin
/// policy (M9); failures fail closed with the cause.
/// </summary>
public static class AiToolEndpoints
{
    /// <summary>
    /// Lists the AI tools the caller may invoke.
    /// </summary>
    public static async Task<IResult> ListToolsAsync(
        ClaimsPrincipal user,
        AiToolPermissionService permissions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(permissions);

        var tools = await permissions.ListAuthorizedToolsAsync(user, cancellationToken);
        return Results.Json(tools.Select(tool => new
        {
            tool.Module,
            tool.ToolName,
            tool.Description,
            riskTier = (int)tool.RiskTier,
            tool.WorkflowDefinitionId
        }));
    }

    /// <summary>
    /// Invokes one AI tool with a JSON object body.
    /// </summary>
    public static async Task<IResult> InvokeToolAsync(
        string toolName,
        ClaimsPrincipal user,
        HttpRequest request,
        AiToolExecutionService execution,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(execution);

        JsonNode? input;
        try
        {
            using var reader = new StreamReader(request.Body);
            input = JsonNode.Parse(await reader.ReadToEndAsync(cancellationToken));
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { error = "the request body must be valid JSON." });
        }

        if (input is null)
        {
            return Results.BadRequest(new { error = "the request body must be a JSON object." });
        }

        try
        {
            var stored = await execution.InvokeAsync(
                user,
                toolName,
                input,
                request.Headers["X-Tenant-Id"].FirstOrDefault(),
                cancellationToken);
            return Results.Text(
                AiToolExecutionService.SerializeResult(stored),
                "application/json");
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
        catch (UnauthorizedAccessException ex)
        {
            return Results.Json(new { error = ex.Message }, statusCode: 403);
        }
        catch (ArgumentException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            // Contract and tier failures fail closed with the cause.
            return Results.Json(new { error = ex.Message }, statusCode: 422);
        }
    }
}
