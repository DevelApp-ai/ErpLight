using System.Text.Json;
using System.Text.Json.Nodes;
using ERP.SharedKernel.Legal;
using Microsoft.AspNetCore.Http;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// The obligation monitoring human task HTTP surface (TDS v3.0 section
/// 6.7, milestone M17): start a watch on a due obligation, read one
/// watch, list watching entries, and record the human fulfillment
/// confirmation. The endpoints sit on the SharedKernel IObligationFlow
/// seam, so they stay engine-free and only map the contract to HTTP.
/// The 200/422/404/400 mapping mirrors the approval surface: refusals
/// are 422, unknown obligations and watches are 404, malformed bodies
/// are 400.
/// </summary>
public static class ObligationEndpoints
{
    /// <summary>
    /// Starts a watch on one due obligation: the body carries the
    /// obligation id, the optional tenant, the requester and an optional
    /// summary for the confirmer.
    /// </summary>
    public static async Task<IResult> WatchObligationAsync(
        IObligationFlow obligations,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(obligations);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (ObligationBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        var rawObligationId = (string?)root["obligationId"];
        if (string.IsNullOrWhiteSpace(rawObligationId))
        {
            return Results.BadRequest(new { error = "The 'obligationId' property is required." });
        }

        if (!Guid.TryParse(rawObligationId, out var obligationId))
        {
            return Results.BadRequest(new { error = "The 'obligationId' property must be a GUID." });
        }

        if (!OptionalGuidOf(root, "tenantId", out var tenantId, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var requestedBy = (string?)root["requestedBy"] ?? string.Empty;
        var summary = (string?)root["summary"];
        try
        {
            var watch = await obligations.StartWatchAsync(
                new ObligationWatchRequest(obligationId, tenantId, requestedBy, summary),
                DateOnly.FromDateTime(DateTime.UtcNow),
                cancellationToken);
            return Results.Ok(WatchBody(watch));
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Results.Json(
                new { error = ex.Message },
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }
    }

    /// <summary>Reads one obligation watch by obligation id.</summary>
    public static async Task<IResult> GetWatchAsync(
        IObligationFlow obligations,
        Guid obligationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(obligations);

        try
        {
            var watch = await obligations.GetAsync(obligationId, cancellationToken);
            return Results.Ok(WatchBody(watch));
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Lists the watching entries, optionally scoped to one tenant by
    /// the query parameter.
    /// </summary>
    public static async Task<IResult> ListWatchingAsync(
        IObligationFlow obligations,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(obligations);

        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            if (!Guid.TryParse(tenantId, out var scope))
            {
                return Results.BadRequest(new { error = "The 'tenantId' query parameter must be a GUID." });
            }

            var scoped = await obligations.ListWatchingAsync(scope, cancellationToken);
            return Results.Ok(new { watches = scoped.Select(WatchBody) });
        }

        var watching = await obligations.ListWatchingAsync(null, cancellationToken);
        return Results.Ok(new { watches = watching.Select(WatchBody) });
    }

    /// <summary>
    /// Records the human fulfillment confirmation on a watch: the body
    /// carries the confirmer.
    /// </summary>
    public static async Task<IResult> FulfillObligationAsync(
        IObligationFlow obligations,
        Guid obligationId,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(obligations);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (ObligationBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        var fulfilledBy = (string?)root["fulfilledBy"];
        if (string.IsNullOrWhiteSpace(fulfilledBy))
        {
            return Results.BadRequest(new { error = "The 'fulfilledBy' property is required." });
        }

        try
        {
            var watch = await obligations.FulfillAsync(obligationId, fulfilledBy, cancellationToken);
            return Results.Ok(WatchBody(watch));
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Results.Json(
                new { error = ex.Message },
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }
    }

    private static object WatchBody(ObligationWatch watch)
        => new
        {
            obligationId = watch.ObligationId,
            contractRef = watch.ContractRef,
            obligationType = watch.ObligationType,
            dueOn = watch.DueOn,
            tenantId = watch.TenantId,
            requestedBy = watch.RequestedBy,
            summary = watch.Summary,
            status = watch.Status.ToString().ToLowerInvariant(),
            fulfilledBy = watch.FulfilledBy,
            fulfilledAtUtc = watch.FulfilledAtUtc,
            workflowInstanceId = watch.WorkflowInstanceId,
        };

    private static async Task<JsonObject> ParseObjectAsync(Stream body, CancellationToken cancellationToken)
    {
        JsonNode? node;
        try
        {
            node = await JsonNode.ParseAsync(body, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            throw new ObligationBodyException("The request body is not valid JSON.");
        }

        if (node is not JsonObject root)
        {
            throw new ObligationBodyException("The request body must be a JSON document.");
        }

        return root;
    }

    /// <summary>
    /// Reads an optional GUID property (null when absent); a present but
    /// malformed value is an error.
    /// </summary>
    private static bool OptionalGuidOf(JsonObject root, string property, out Guid? value, out string? error)
    {
        var raw = (string?)root[property];
        if (raw is null)
        {
            value = null;
            error = null;
            return true;
        }

        if (Guid.TryParse(raw, out var parsed))
        {
            value = parsed;
            error = null;
            return true;
        }

        value = null;
        error = $"The '{property}' property must be a GUID.";
        return false;
    }

    /// <summary>
    /// Raised when the request body is not a valid JSON object; mapped
    /// to 400 by the callers.
    /// </summary>
    private sealed class ObligationBodyException(string message) : Exception(message);
}
