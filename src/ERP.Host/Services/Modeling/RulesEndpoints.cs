using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ERP.ModelingPrimitives;
using Microsoft.AspNetCore.Http;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// The rules HTTP surface (TDS v3.0 section 6.7, milestone M17): tier T2
/// decision tables as versioned registry data: registration, the
/// tenant-aware effective-table read, and server-side evaluation with the
/// why-panel trace. The 200/422/404/400 mapping mirrors the modeling
/// surface: refusals are 422 with the engine's issues, unknown codes are
/// 404, and malformed bodies are 400.
/// </summary>
public static class RulesEndpoints
{
    // The same options the service stores with: camelCase documents and
    // readable enum strings on the wire.
    private static readonly JsonSerializerOptions Serialization = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// Registers (or replaces) one version of a decision table; the body
    /// is the table document itself.
    /// </summary>
    public static async Task<IResult> RegisterDecisionTableAsync(
        IDecisionTableService rules,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (RulesBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        DecisionTable? table;
        try
        {
            table = root.Deserialize<DecisionTable>(Serialization);
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { error = "The request body is not a valid decision table document." });
        }

        if (table is null
            || table.Inputs is null
            || table.Outputs is null
            || table.Rules is null)
        {
            // Deserializing a constructor-parameter type fills missing
            // members with their type defaults, so an incomplete document
            // arrives as null collections instead of a JsonException;
            // the shape check keeps those out of the service.
            return Results.BadRequest(new { error = "The request body is not a valid decision table document." });
        }

        try
        {
            await rules.RegisterAsync(table, cancellationToken);
            return Results.Ok(new
            {
                code = table.Code,
                version = table.Version,
                tenantId = table.TenantId,
                isPublished = table.IsPublished,
            });
        }
        catch (InvalidOperationException ex)
        {
            return Results.Json(
                new { error = ex.Message },
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }
    }

    /// <summary>
    /// Serves the effective table for a code: the highest published tenant
    /// version from the X-Tenant-Id header wins over the shared base.
    /// </summary>
    public static async Task<IResult> GetEffectiveDecisionTableAsync(
        IDecisionTableService rules,
        string code,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(code);

        if (!TryParseTenantId(tenantId, out var tenantScope, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        try
        {
            var table = await rules.GetEffectiveAsync(code, tenantScope, cancellationToken);
            // The wire document keeps the enum strings readable, matching
            // the stored documents; the explicit status keeps the
            // IStatusCodeHttpResult contract the tests assert on.
            return Results.Json(table, Serialization, statusCode: StatusCodes.Status200OK);
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Evaluates an entity instance against the effective table of a code
    /// and returns the outputs with the why-panel trace.
    /// </summary>
    public static async Task<IResult> EvaluateAsync(
        IDecisionTableService rules,
        Stream body,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (RulesBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        var code = (string?)root["code"];
        if (string.IsNullOrWhiteSpace(code))
        {
            return Results.BadRequest(new { error = "The 'code' property is required." });
        }

        if (!TryParseTenantId(tenantId, out var tenantScope, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var instance = root["instance"] as JsonObject;
        try
        {
            var decision = await rules.EvaluateAsync(code, instance, tenantScope, cancellationToken);
            return Results.Ok(new
            {
                matched = decision.Matched,
                outputs = decision.Outputs,
                explanations = decision.Explanations.Select(explanation => new
                {
                    rule = explanation.Rule,
                    conditions = explanation.Conditions,
                    outputs = explanation.Outputs,
                }),
                why = decision.Why,
                matchedRuleCount = decision.MatchedRuleCount,
            });
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
    }

    private static async Task<JsonObject> ParseObjectAsync(Stream body, CancellationToken cancellationToken)
    {
        JsonNode? node;
        try
        {
            node = await JsonNode.ParseAsync(body, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            throw new RulesBodyException("The request body is not valid JSON.");
        }

        if (node is not JsonObject root)
        {
            throw new RulesBodyException("The request body must be a JSON document.");
        }

        return root;
    }

    private static bool TryParseTenantId(string? tenantId, out Guid? value, out string? error)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            value = null;
            error = null;
            return true;
        }

        if (Guid.TryParse(tenantId, out var parsed))
        {
            value = parsed;
            error = null;
            return true;
        }

        value = null;
        error = "The 'X-Tenant-Id' header must be a GUID.";
        return false;
    }

    /// <summary>
    /// Raised when the request body is not a valid JSON object; mapped
    /// to 400 by the callers.
    /// </summary>
    private sealed class RulesBodyException(string message) : Exception(message);
}
