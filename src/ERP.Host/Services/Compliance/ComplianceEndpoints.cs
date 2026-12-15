using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ERP.Host.Data;
using Microsoft.AspNetCore.Http;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The host compliance HTTP surface (TDS v3.0 section 10, milestone
/// M18): the GDPR data map, the erasure drill with legal holds, the
/// retention policy table with clock resolution, and the tenant-scoped
/// audit store. Rule refusals map to 422 with the reason, unknown ids
/// map to 404, malformed bodies map to 400. Every endpoint stays
/// behind RequireAuthorization, like every other API surface. The
/// compliance pack export (part 4) assembles these surfaces into the
/// regulator-ready bundle.
/// </summary>
public static class ComplianceEndpoints
{
    /// <summary>
    /// Generates the GDPR data map from the active core schemas in the
    /// registry; the X-Tenant-Id header tags the generated map.
    /// </summary>
    public static async Task<IResult> GenerateDataMapAsync(
        IDataMapService dataMap,
        string? tenantHeader,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataMap);

        if (!OptionalTenantOf(tenantHeader, out var tenantId, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        try
        {
            var document = await dataMap.GenerateAsync(tenantId, cancellationToken);
            return Results.Ok(new
            {
                tenantId = document.TenantId,
                generatedAtUtc = document.GeneratedAtUtc,
                entries = document.Entries.Select(entry => new
                {
                    entry.Module,
                    entry.Entity,
                    entry.Path,
                    entry.Category,
                    entry.DataOwner,
                    entry.RetentionClass,
                }),
            });
        }
        catch (ArgumentException ex)
        {
            // A malformed annotation in a registered schema is a
            // governance failure, not a bad request.
            return Unprocessable(ex.Message);
        }
    }

    /// <summary>
    /// Executes the GDPR erasure drill for one data subject and returns
    /// the request record with the executed plan.
    /// </summary>
    public static async Task<IResult> RequestErasureAsync(
        IErasureService erasure,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(erasure);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (ComplianceBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        if (!RequiredGuidOf(root, "partyRef", out var partyRef, out var partyError))
        {
            return Results.BadRequest(new { error = partyError });
        }

        if (!OptionalGuidOf(root, "tenantId", out var tenantId, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var requestedBy = (string?)root["requestedBy"];
        if (string.IsNullOrWhiteSpace(requestedBy))
        {
            return Results.BadRequest(new { error = "The 'requestedBy' property is required." });
        }

        try
        {
            var result = await erasure.ExecuteErasureAsync(
                partyRef, tenantId, requestedBy, (string?)root["reason"], cancellationToken);
            return Results.Ok(new
            {
                result.Request.Id,
                result.Request.PartyRef,
                result.Request.TenantId,
                result.Request.RequestedBy,
                result.Request.Reason,
                result.Request.Status,
                result.Request.ExecutedSteps,
                result.Request.RetainedSteps,
                result.Request.RequestedAtUtc,
                plan = new
                {
                    steps = result.Plan.Steps.Select(step => new
                    {
                        step.Module,
                        step.Entity,
                        step.Path,
                        step.Category,
                        action = step.Action.ToString(),
                        step.Reason,
                    }),
                    secondaryStores = result.Plan.SecondaryStores.Select(store => new
                    {
                        store.Store,
                        store.Action,
                        store.Reason,
                    }),
                },
            });
        }
        catch (InvalidOperationException ex)
        {
            return Unprocessable(ex.Message);
        }
    }

    /// <summary>
    /// Serves one erasure request record with its executed plan.
    /// </summary>
    public static async Task<IResult> GetErasureRequestAsync(
        IErasureService erasure,
        Guid requestId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(erasure);

        try
        {
            var request = await erasure.GetRequestAsync(requestId, cancellationToken);
            return Results.Ok(new
            {
                request.Id,
                request.PartyRef,
                request.TenantId,
                request.RequestedBy,
                request.Reason,
                request.Status,
                request.ExecutedSteps,
                request.RetainedSteps,
                request.RequestedAtUtc,
                request.CompletedAtUtc,
                plan = ParsePlan(request.PlanJson),
            });
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Lists the erasure request records newest first; a tenant id
    /// lists only that tenant's requests.
    /// </summary>
    public static async Task<IResult> ListErasureRequestsAsync(
        IErasureService erasure,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(erasure);

        if (!OptionalTenantOf(tenantId, out var tenant, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var requests = await erasure.ListRequestsAsync(tenant, cancellationToken);
        return Results.Ok(new
        {
            requests = requests.Select(request => new
            {
                request.Id,
                request.PartyRef,
                request.TenantId,
                request.RequestedBy,
                request.Status,
                request.ExecutedSteps,
                request.RetainedSteps,
                request.RequestedAtUtc,
            }),
        });
    }

    /// <summary>
    /// Adds a legal hold blocking erasure for one entity scope.
    /// </summary>
    public static async Task<IResult> AddLegalHoldAsync(
        IErasureService erasure,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(erasure);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (ComplianceBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        var module = (string?)root["module"];
        var entity = (string?)root["entity"];
        var reason = (string?)root["reason"];
        if (string.IsNullOrWhiteSpace(module) || string.IsNullOrWhiteSpace(entity) || string.IsNullOrWhiteSpace(reason))
        {
            return Results.BadRequest(
                new { error = "The 'module', 'entity' and 'reason' properties are required." });
        }

        if (!OptionalGuidOf(root, "tenantId", out var tenantId, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        try
        {
            var hold = await erasure.AddLegalHoldAsync(module, entity, tenantId, reason, cancellationToken);
            return Results.Ok(new
            {
                hold.Id,
                hold.Module,
                hold.Entity,
                hold.TenantId,
                hold.Reason,
                hold.CreatedAtUtc,
            });
        }
        catch (InvalidOperationException ex)
        {
            return Unprocessable(ex.Message);
        }
    }

    /// <summary>
    /// Lists the legal holds; a tenant id lists that tenant's holds
    /// plus the tenant-agnostic ones.
    /// </summary>
    public static async Task<IResult> ListLegalHoldsAsync(
        IErasureService erasure,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(erasure);

        if (!OptionalTenantOf(tenantId, out var tenant, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var holds = await erasure.ListLegalHoldsAsync(tenant, cancellationToken);
        return Results.Ok(new
        {
            holds = holds.Select(hold => new
            {
                hold.Id,
                hold.Module,
                hold.Entity,
                hold.TenantId,
                hold.Reason,
                hold.CreatedAtUtc,
            }),
        });
    }

    /// <summary>
    /// Upserts one retention policy row.
    /// </summary>
    public static async Task<IResult> RegisterRetentionPolicyAsync(
        IRetentionService retention,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(retention);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (ComplianceBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        var retentionClass = (string?)root["retentionClass"];
        if (string.IsNullOrWhiteSpace(retentionClass))
        {
            return Results.BadRequest(new { error = "The 'retentionClass' property is required." });
        }

        if (root["retentionDays"] is not JsonValue daysValue || !daysValue.TryGetValue<int>(out var retentionDays))
        {
            return Results.BadRequest(
                new { error = "The 'retentionDays' property is required and must be an integer." });
        }

        try
        {
            var policy = await retention.RegisterPolicyAsync(
                retentionClass, retentionDays, (string?)root["legalBasis"], (string?)root["description"], cancellationToken);
            return Results.Ok(new
            {
                policy.RetentionClass,
                policy.RetentionDays,
                policy.LegalBasis,
                policy.Description,
                policy.UpdatedAtUtc,
            });
        }
        catch (InvalidOperationException ex)
        {
            return Unprocessable(ex.Message);
        }
    }

    /// <summary>
    /// Lists the retention policies in class order.
    /// </summary>
    public static async Task<IResult> ListRetentionPoliciesAsync(
        IRetentionService retention,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(retention);

        var policies = await retention.ListPoliciesAsync(cancellationToken);
        return Results.Ok(new
        {
            policies = policies.Select(policy => new
            {
                policy.RetentionClass,
                policy.RetentionDays,
                policy.LegalBasis,
                policy.Description,
                policy.UpdatedAtUtc,
            }),
        });
    }

    /// <summary>
    /// Resolves one record's retention state: the governing policy and
    /// the DueOn date the retention clock runs out.
    /// </summary>
    public static async Task<IResult> EvaluateRetentionAsync(
        IRetentionService retention,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(retention);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (ComplianceBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        var retentionClass = (string?)root["retentionClass"];
        if (string.IsNullOrWhiteSpace(retentionClass))
        {
            return Results.BadRequest(new { error = "The 'retentionClass' property is required." });
        }

        if (!RequiredDateOf(root, "createdOn", out var createdOn, out var dateError))
        {
            return Results.BadRequest(new { error = dateError });
        }

        try
        {
            var evaluation = await retention.EvaluateAsync(retentionClass, createdOn, cancellationToken);
            return Results.Ok(new
            {
                evaluation.RetentionClass,
                evaluation.RetentionDays,
                evaluation.LegalBasis,
                evaluation.DueOn,
            });
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Lists audit entries newest first; a tenant id lists only that
    /// tenant's entries, an optional module filter narrows to one
    /// module.
    /// </summary>
    public static async Task<IResult> ListAuditAsync(
        IAuditService audit,
        string? tenantId,
        string? module,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audit);

        if (!OptionalTenantOf(tenantId, out var tenant, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var entries = await audit.ListAsync(tenant, module, limit: 200, cancellationToken);
        return Results.Ok(new
        {
            entries = entries.Select(entry => new
            {
                entry.Id,
                entry.TenantId,
                entry.Actor,
                entry.Action,
                entry.Module,
                entry.Entity,
                entry.RecordId,
                entry.PayloadJson,
                entry.RetentionClass,
                entry.OccurredAtUtc,
            }),
        });
    }

    /// <summary>
    /// Parses the request body into a JSON object; anything else is a
    /// body error mapped to 400 by the callers.
    /// </summary>
    private static async Task<JsonObject> ParseObjectAsync(Stream body, CancellationToken cancellationToken)
    {
        JsonNode? document;
        try
        {
            document = await JsonNode.ParseAsync(body, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            throw new ComplianceBodyException("The request body is not valid JSON.");
        }

        if (document is not JsonObject root)
        {
            throw new ComplianceBodyException("The request body must be a JSON document.");
        }

        return root;
    }

    /// <summary>
    /// Reads an optional tenant id (header or query); a present but
    /// malformed value is an error.
    /// </summary>
    private static bool OptionalTenantOf(string? raw, out Guid? tenantId, out string? error)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            tenantId = null;
            error = null;
            return true;
        }

        if (Guid.TryParse(raw, out var parsed))
        {
            tenantId = parsed;
            error = null;
            return true;
        }

        tenantId = null;
        error = "The tenant id must be a GUID.";
        return false;
    }

    /// <summary>
    /// Reads a required GUID property; the error names the property when
    /// missing or malformed.
    /// </summary>
    private static bool RequiredGuidOf(JsonObject root, string property, out Guid value, out string? error)
    {
        if ((string?)root[property] is { } raw && Guid.TryParse(raw, out value))
        {
            error = null;
            return true;
        }

        value = Guid.Empty;
        error = $"The '{property}' property is required and must be a GUID.";
        return false;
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
    /// Reads a required ISO date property (yyyy-MM-dd).
    /// </summary>
    private static bool RequiredDateOf(JsonObject root, string property, out DateOnly value, out string? error)
    {
        if ((string?)root[property] is { } raw && DateOnly.TryParse(raw, CultureInfo.InvariantCulture, out value))
        {
            error = null;
            return true;
        }

        value = default;
        error = $"The '{property}' property is required and must be an ISO date (yyyy-MM-dd).";
        return false;
    }

    private static JsonNode? ParsePlan(string planJson)
        => string.IsNullOrWhiteSpace(planJson) ? null : JsonNode.Parse(planJson);

    private static IResult Unprocessable(string message)
        => Results.Json(
            new { error = message },
            statusCode: StatusCodes.Status422UnprocessableEntity);

    /// <summary>
    /// Raised when the request body is not a valid JSON object; mapped
    /// to 400 by the callers.
    /// </summary>
    private sealed class ComplianceBodyException(string message) : Exception(message);
}
