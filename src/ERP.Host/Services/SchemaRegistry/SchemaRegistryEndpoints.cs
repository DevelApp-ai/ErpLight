using System.Text.Json;
using System.Text.Json.Nodes;
using ERP.SchemaRegistry;
using Microsoft.AspNetCore.Http;

namespace ERP.Host.Services.SchemaRegistry;

/// <summary>
/// The host-owned effective-schema HTTP surface (TDS v3.0 sections 4.3 and
/// 4.4, milestone M15):
/// GET /api/schema-registry/{module}/{entity}/effective serves the tenant's
/// effective schema as application/schema+json (the serving convention of
/// the per-plugin schema endpoint, R9), and
/// POST /api/schema-registry/{module}/{entity}/validate runs write-path
/// validation on the posted document (200 valid, 422 with JSON-Pointer
/// instance paths per violation). The tenant is identified by the
/// X-Tenant-Id header (the host carries no tenant context yet, so the
/// header mirrors the Postmaster X-User-Id identity-header convention).
/// Both endpoints stay behind RequireAuthorization, like every other API
/// surface.
/// </summary>
public static class SchemaRegistryEndpoints
{
    /// <summary>
    /// Serves the tenant's effective schema; the caller passes the
    /// X-Tenant-Id header value.
    /// </summary>
    public static async Task<IResult> GetEffectiveSchemaAsync(
        ISchemaRegistryService schemaRegistry,
        string module,
        string entity,
        string? tenantHeader,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schemaRegistry);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(entity);

        if (!Guid.TryParse(tenantHeader, out var tenantId))
        {
            return Results.BadRequest(
                new { error = "The X-Tenant-Id header is required and must be a GUID." });
        }

        try
        {
            var effective = await schemaRegistry.GetEffectiveSchemaAsync(tenantId, module, entity, cancellationToken);
            return Results.Text(
                effective.Schema.ToJsonString(), "application/schema+json", StatusCodes.Status200OK);
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
        catch (SchemaCompositionConflictException ex)
        {
            return Results.Json(
                new
                {
                    error = ex.Message,
                    conflicts = ex.Conflicts.Select(conflict => new
                    {
                        conflict.PropertyName,
                        conflict.Keyword,
                        conflict.Reason,
                        layer = conflict.Layer.ToString(),
                        conflict.OverlayName,
                        conflict.OverlayVersion,
                    }),
                },
                statusCode: StatusCodes.Status409Conflict);
        }
    }

    /// <summary>
    /// Validates the posted write-path document against the tenant's
    /// effective schema; the caller passes the X-Tenant-Id header value and
    /// the request body stream.
    /// </summary>
    public static async Task<IResult> ValidateDocumentAsync(
        ISchemaRegistryService schemaRegistry,
        string module,
        string entity,
        string? tenantHeader,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schemaRegistry);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(body);

        if (!Guid.TryParse(tenantHeader, out var tenantId))
        {
            return Results.BadRequest(
                new { error = "The X-Tenant-Id header is required and must be a GUID." });
        }

        JsonNode? document;
        try
        {
            document = await JsonNode.ParseAsync(body, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { error = "The request body is not valid JSON." });
        }

        if (document is null)
        {
            return Results.BadRequest(new { error = "The request body must be a JSON document." });
        }

        try
        {
            var outcome = await schemaRegistry.ValidateWriteAsync(tenantId, module, entity, document, cancellationToken);
            if (outcome.IsValid)
            {
                return Results.Ok(new { isValid = true });
            }

            return Results.Json(
                new
                {
                    isValid = false,
                    issues = outcome.Issues.Select(issue => new
                    {
                        issue.InstancePath,
                        issue.SchemaPath,
                        issue.Keyword,
                        issue.Message,
                    }),
                },
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
        catch (SchemaCompositionConflictException ex)
        {
            return Results.Json(
                new
                {
                    error = ex.Message,
                    conflicts = ex.Conflicts.Select(conflict => new
                    {
                        conflict.PropertyName,
                        conflict.Keyword,
                        conflict.Reason,
                        layer = conflict.Layer.ToString(),
                        conflict.OverlayName,
                        conflict.OverlayVersion,
                    }),
                },
                statusCode: StatusCodes.Status409Conflict);
        }
    }
}
