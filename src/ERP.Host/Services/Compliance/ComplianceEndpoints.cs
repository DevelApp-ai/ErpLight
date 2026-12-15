using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The compliance HTTP surface (TDS v3.0 section 10, milestone M18): the
/// GDPR pack: the data map, the retention policies and clock, the legal
/// holds, the erasure drill and its records, and the tenant-scoped audit
/// store. The 200/422/404/400 mapping mirrors the modeling and rules
/// surfaces: refusals are 422, unknown ids are 404, malformed bodies are
/// 400.
/// </summary>
public static class ComplianceEndpoints
{
    // The same options the services store with: camelCase documents and
    // readable enum strings on the wire.
    private static readonly JsonSerializerOptions Serialization = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Upserts one retention policy.</summary>
    public static async Task<IResult> RegisterRetentionPolicyAsync(
        IRetentionPolicyService retention,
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

        var retentionClass = ReadString(root, "retentionClass");
        if (string.IsNullOrWhiteSpace(retentionClass))
        {
            return Results.BadRequest(new { error = "The 'retentionClass' property is required." });
        }

        if (root["retentionDays"] is not JsonValue daysValue
            || !daysValue.TryGetValue<int>(out var retentionDays))
        {
            return Results.BadRequest(new { error = "The 'retentionDays' property must be a number." });
        }

        try
        {
            await retention.UpsertAsync(
                retentionClass,
                retentionDays,
                ReadString(root, "legalBasis"),
                ReadString(root, "description"),
                cancellationToken);
            return Results.Ok(new { retentionClass, retentionDays });
        }
        catch (InvalidOperationException ex)
        {
            return Results.Json(
                new { error = ex.Message },
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }
    }

    /// <summary>Lists every retention policy.</summary>
    public static async Task<IResult> ListRetentionPoliciesAsync(
        IRetentionPolicyService retention,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(retention);

        var policies = await retention.ListAsync(cancellationToken);
        return Results.Json(policies, Serialization, statusCode: StatusCodes.Status200OK);
    }

    /// <summary>Evaluates one record's retention state against the policy table.</summary>
    public static async Task<IResult> EvaluateRetentionAsync(
        IRetentionPolicyService retention,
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

        var retentionClass = ReadString(root, "retentionClass");
        if (string.IsNullOrWhiteSpace(retentionClass))
        {
            return Results.BadRequest(new { error = "The 'retentionClass' property is required." });
        }

        var createdOnText = ReadString(root, "createdOn");
        if (string.IsNullOrWhiteSpace(createdOnText)
            || !DateOnly.TryParseExact(createdOnText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var createdOn))
        {
            return Results.BadRequest(new { error = "The 'createdOn' property must be an ISO date (yyyy-MM-dd)." });
        }

        try
        {
            var evaluation = await retention.EvaluateAsync(retentionClass, createdOn, cancellationToken);
            return Results.Ok(new
            {
                retentionClass = evaluation.RetentionClass,
                retentionDays = evaluation.RetentionDays,
                legalBasis = evaluation.LegalBasis,
                dueOn = evaluation.DueOn,
                isPastRetention = evaluation.IsPastRetention(DateOnly.FromDateTime(DateTime.UtcNow)),
            });
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
    }

    /// <summary>Places a legal hold on one (module, entity) surface.</summary>
    public static async Task<IResult> AddLegalHoldAsync(
        ILegalHoldService holds,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(holds);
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

        var module = ReadString(root, "module");
        var entity = ReadString(root, "entity");
        var reason = ReadString(root, "reason");
        if (string.IsNullOrWhiteSpace(module) || string.IsNullOrWhiteSpace(entity))
        {
            return Results.BadRequest(new { error = "The 'module' and 'entity' properties are required." });
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Results.BadRequest(new { error = "The 'reason' property is required." });
        }

        if (!TryParseTenantId(ReadString(root, "tenantId"), out var tenantId, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        try
        {
            var hold = await holds.AddAsync(module, entity, reason, tenantId, cancellationToken);
            return Results.Ok(new { holdId = hold.Id, module, entity, reason, tenantId });
        }
        catch (InvalidOperationException ex)
        {
            return Results.Json(
                new { error = ex.Message },
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }
    }

    /// <summary>Lists the active legal holds of a tenant scope.</summary>
    public static async Task<IResult> ListLegalHoldsAsync(
        ILegalHoldService holds,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(holds);

        if (!TryParseTenantId(tenantId, out var tenantScope, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var active = await holds.ListActiveAsync(tenantScope, cancellationToken);
        return Results.Json(active, Serialization, statusCode: StatusCodes.Status200OK);
    }

    /// <summary>Releases a legal hold.</summary>
    public static async Task<IResult> ReleaseLegalHoldAsync(
        ILegalHoldService holds,
        Guid holdId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(holds);

        try
        {
            await holds.ReleaseAsync(holdId, cancellationToken);
            return Results.Ok(new { holdId, released = true });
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

    /// <summary>Runs one GDPR erasure drill for a data subject.</summary>
    public static async Task<IResult> RunErasureDrillAsync(
        IGdprService gdpr,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(gdpr);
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

        if (root["subjectRef"] is not JsonValue subjectValue
            || !subjectValue.TryGetValue<string>(out var subjectText)
            || !Guid.TryParse(subjectText, out var subjectRef))
        {
            return Results.BadRequest(new { error = "The 'subjectRef' property must be a GUID." });
        }

        if (!TryParseTenantId(ReadString(root, "tenantId"), out var tenantId, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var actor = ReadString(root, "actor");
        try
        {
            var drill = await gdpr.RunErasureDrillAsync(
                subjectRef, tenantId, string.IsNullOrWhiteSpace(actor) ? "gdpr-drill" : actor!, cancellationToken);
            return Results.Ok(new
            {
                recordId = drill.Record.Id,
                subjectRef = drill.Record.SubjectRef,
                tenantId = drill.Record.TenantId,
                status = drill.Record.Status,
                plan = drill.Plan,
                result = drill.Result,
            });
        }
        catch (InvalidOperationException ex)
        {
            return Results.Json(
                new { error = ex.Message },
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }
    }

    /// <summary>Lists the erasure records of a tenant scope.</summary>
    public static async Task<IResult> ListErasureRecordsAsync(
        IGdprService gdpr,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(gdpr);

        if (!TryParseTenantId(tenantId, out var tenantScope, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var records = await gdpr.ListErasureRecordsAsync(tenantScope, cancellationToken);
        return Results.Json(records, Serialization, statusCode: StatusCodes.Status200OK);
    }

    /// <summary>Serves the tenant's GDPR data map (X-Tenant-Id header scopes it).</summary>
    public static async Task<IResult> GetDataMapAsync(
        IGdprService gdpr,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(gdpr);

        if (!TryParseTenantId(tenantId, out var tenantScope, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var dataMap = await gdpr.BuildDataMapAsync(tenantScope, cancellationToken);
        return Results.Json(dataMap, Serialization, statusCode: StatusCodes.Status200OK);
    }

    /// <summary>Appends one audit fact.</summary>
    public static async Task<IResult> AppendAuditEntryAsync(
        IAuditStore audit,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audit);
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

        var actor = ReadString(root, "actor");
        var action = ReadString(root, "action");
        var entityType = ReadString(root, "entityType");
        var entityId = ReadString(root, "entityId");
        if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(action)
            || string.IsNullOrWhiteSpace(entityType) || string.IsNullOrWhiteSpace(entityId))
        {
            return Results.BadRequest(new
            {
                error = "The 'actor', 'action', 'entityType' and 'entityId' properties are required."
            });
        }

        if (!TryParseTenantId(ReadString(root, "tenantId"), out var tenantId, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var entry = await audit.AppendAsync(
            tenantId,
            actor!,
            action!,
            entityType!,
            entityId!,
            root["payload"] as JsonObject,
            ReadString(root, "retentionClass"),
            cancellationToken);
        return Results.Ok(new { auditId = entry.Id });
    }

    /// <summary>Queries the audit trail, oldest first.</summary>
    public static async Task<IResult> QueryAuditAsync(
        IAuditStore audit,
        string? tenantId,
        string? fromUtc,
        string? toUtc,
        string? entityType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audit);

        if (!TryParseTenantId(tenantId, out var tenantScope, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        DateTime? from = null;
        if (!string.IsNullOrWhiteSpace(fromUtc))
        {
            if (!DateTime.TryParse(fromUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsedFrom))
            {
                return Results.BadRequest(new { error = "The 'fromUtc' parameter must be an ISO date-time." });
            }

            from = DateTime.SpecifyKind(parsedFrom, DateTimeKind.Utc);
        }

        DateTime? to = null;
        if (!string.IsNullOrWhiteSpace(toUtc))
        {
            if (!DateTime.TryParse(toUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsedTo))
            {
                return Results.BadRequest(new { error = "The 'toUtc' parameter must be an ISO date-time." });
            }

            to = DateTime.SpecifyKind(parsedTo, DateTimeKind.Utc);
        }

        var entries = await audit.QueryAsync(tenantScope, from, to, entityType, cancellationToken);
        return Results.Json(entries, Serialization, statusCode: StatusCodes.Status200OK);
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
            throw new ComplianceBodyException("The request body is not valid JSON.");
        }

        if (node is not JsonObject root)
        {
            throw new ComplianceBodyException("The request body must be a JSON document.");
        }

        return root;
    }

    private static string? ReadString(JsonObject root, string property)
    {
        return root[property] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : null;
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
        error = $"tenantId '{tenantId}' must be a GUID";
        return false;
    }

    private sealed class ComplianceBodyException(string message) : Exception(message);
}
