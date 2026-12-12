using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ERP.Host.Data;
using ERP.ModelingPrimitives;
using Microsoft.AspNetCore.Http;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// The host modeling HTTP surface (TDS v3.0 section 6, milestone M16):
/// the UI-facing contracts over the primitive families: status
/// transition preview and legal targets (the UI pre-checks with the
/// same engine the write path applies), taxonomy breadcrumbs, the
/// stale-fields view, propagation planning, and the write/query
/// endpoints for categories, relationships, contact mechanisms and
/// contracts. Rule refusals map to 422 with the engine's reason, unknown
/// ids map to 404, malformed bodies map to 400. Every endpoint stays
/// behind RequireAuthorization, like every other API surface. The
/// json-subschema-form widget rendering on top of these contracts is a
/// jsf-repo follow-up.
/// </summary>
public static class ModelingEndpoints
{
    /// <summary>
    /// Pre-checks a status transition: the decision with the evaluated
    /// guard, the legal targets and the effect keys the transition would
    /// emit. Refusals are data, not errors, so a registered machine
    /// always answers 200.
    /// </summary>
    public static async Task<IResult> PreviewStatusAsync(
        IStatusService status,
        string module,
        string entity,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (ModelingBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        var from = (string?)root["from"];
        var to = (string?)root["to"];
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to))
        {
            return Results.BadRequest(new { error = "The 'from' and 'to' statuses are required." });
        }

        var instance = root["instance"] as JsonObject;
        try
        {
            var preview = await status.PreviewAsync(module, entity, from, to, instance, cancellationToken);
            return Results.Ok(new
            {
                allowed = preview.Decision.Allowed,
                guard = preview.Decision.Guard,
                reason = preview.Decision.Reason,
                legalTargets = preview.LegalTargets,
                effectKeys = preview.EffectKeys,
            });
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Serves the legal target statuses of a source status for UI status
    /// pickers.
    /// </summary>
    public static async Task<IResult> GetLegalTargetsAsync(
        IStatusService status,
        string module,
        string entity,
        string from,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(from);

        try
        {
            var targets = await status.GetLegalTargetsAsync(module, entity, from, cancellationToken);
            return Results.Ok(new { targets });
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Adds a taxonomy category (root or child) and returns the persisted
    /// row with its materialized path.
    /// </summary>
    public static async Task<IResult> AddCategoryAsync(
        ITaxonomyService taxonomy,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(taxonomy);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (ModelingBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        var name = (string?)root["name"];
        if (string.IsNullOrWhiteSpace(name))
        {
            return Results.BadRequest(new { error = "The category 'name' is required." });
        }

        if (!OptionalGuidOf(root, "parentId", out var parentId, out var parentError))
        {
            return Results.BadRequest(new { error = parentError });
        }

        if (!OptionalGuidOf(root, "tenantId", out var tenantId, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var isSealed = (bool?)root["isSealed"] ?? false;
        try
        {
            var category = await taxonomy.AddCategoryAsync(name, parentId, isSealed, tenantId, cancellationToken);
            return Results.Ok(new
            {
                category.Id,
                category.ParentId,
                category.Name,
                category.Sealed,
                category.TenantId,
                category.Path,
                category.UsageCount,
            });
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Unprocessable(ex);
        }
    }

    /// <summary>
    /// Serves the breadcrumb view of a category: the display path root
    /// first and the materialized ltree path.
    /// </summary>
    public static async Task<IResult> GetBreadcrumbAsync(
        ITaxonomyService taxonomy,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(taxonomy);

        try
        {
            var breadcrumb = await taxonomy.GetBreadcrumbAsync(id, cancellationToken);
            return Results.Ok(new { breadcrumb.Breadcrumb, breadcrumb.Path });
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Adds a temporal relationship after the engine rules pass (legal
    /// parties and period, no overlap for the pair and type, the type's
    /// cardinality maximum).
    /// </summary>
    public static async Task<IResult> AddRelationshipAsync(
        IRelationshipService relationships,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(relationships);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (ModelingBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        if (!RequiredGuidOf(root, "fromPartyRef", out var fromPartyRef, out var fromError))
        {
            return Results.BadRequest(new { error = fromError });
        }

        if (!RequiredGuidOf(root, "toPartyRef", out var toPartyRef, out var toError))
        {
            return Results.BadRequest(new { error = toError });
        }

        var typeCode = (string?)root["typeCode"];
        if (string.IsNullOrWhiteSpace(typeCode))
        {
            return Results.BadRequest(new { error = "The relationship 'typeCode' is required." });
        }

        if (!RequiredDateOf(root, "validFrom", out var validFrom, out var fromDateError))
        {
            return Results.BadRequest(new { error = fromDateError });
        }

        if (!OptionalDateOf(root, "validTo", out var validTo, out var toDateError))
        {
            return Results.BadRequest(new { error = toDateError });
        }

        var attributes = root["attributes"] as JsonObject;
        try
        {
            var relationship = await relationships.AddRelationshipAsync(
                new Relationship(fromPartyRef, toPartyRef, typeCode, validFrom, validTo, attributes),
                cancellationToken);
            return Results.Ok(new
            {
                relationship.Id,
                relationship.FromPartyRef,
                relationship.ToPartyRef,
                relationship.TypeCode,
                relationship.ValidFrom,
                relationship.ValidTo,
                relationship.AttributesJson,
            });
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Unprocessable(ex);
        }
    }

    /// <summary>
    /// Lists the relationships in effect on a day (default today) where
    /// the party is on either side.
    /// </summary>
    public static async Task<IResult> ListEffectiveRelationshipsAsync(
        IRelationshipService relationships,
        Guid partyRef,
        string? on,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(relationships);

        if (!OptionalDayOf(on, out var day, out var error))
        {
            return Results.BadRequest(new { error });
        }

        var rows = await relationships.ListEffectiveAsync(partyRef, day, cancellationToken);
        return Results.Ok(new
        {
            relationships = rows.Select(row => new
            {
                row.Id,
                row.FromPartyRef,
                row.ToPartyRef,
                row.TypeCode,
                row.ValidFrom,
                row.ValidTo,
            }),
        });
    }

    /// <summary>
    /// Adds a contact mechanism after the engine rules pass (the type's
    /// format validation, the one-primary-per-type rule).
    /// </summary>
    public static async Task<IResult> AddContactMechanismAsync(
        IContactMechanismService contacts,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contacts);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (ModelingBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        if (!RequiredGuidOf(root, "partyRef", out var partyRef, out var partyError))
        {
            return Results.BadRequest(new { error = partyError });
        }

        var type = (string?)root["type"];
        var value = (string?)root["value"];
        if (string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(value))
        {
            return Results.BadRequest(new { error = "The contact 'type' and 'value' are required." });
        }

        var isPrimary = (bool?)root["isPrimary"] ?? false;
        ChannelConsent? consent = null;
        if (root["consent"] is JsonObject consentNode)
        {
            if (!OptionalDateOf(consentNode, "grantedOn", out var grantedOn, out var grantedError))
            {
                return Results.BadRequest(new { error = grantedError });
            }

            consent = new ChannelConsent((string?)consentNode["basis"], grantedOn, (string?)consentNode["source"]);
        }

        try
        {
            var mechanism = await contacts.AddAsync(
                partyRef, new ContactMechanism(type, value, isPrimary, consent), cancellationToken);
            return Results.Ok(new
            {
                mechanism.Id,
                mechanism.PartyRef,
                mechanism.Type,
                mechanism.Value,
                mechanism.IsPrimary,
                mechanism.ConsentBasis,
                mechanism.ConsentGrantedOn,
                mechanism.ConsentSource,
            });
        }
        catch (InvalidOperationException ex)
        {
            return Unprocessable(ex);
        }
    }

    /// <summary>
    /// Lists the party's contact mechanisms.
    /// </summary>
    public static async Task<IResult> ListContactMechanismsAsync(
        IContactMechanismService contacts,
        Guid partyRef,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contacts);

        var rows = await contacts.ListAsync(partyRef, cancellationToken);
        return Results.Ok(new
        {
            mechanisms = rows.Select(row => new
            {
                row.Id,
                row.PartyRef,
                row.Type,
                row.Value,
                row.IsPrimary,
                row.ConsentBasis,
                row.ConsentGrantedOn,
                row.ConsentSource,
            }),
        });
    }

    /// <summary>
    /// Adds a contract after its validity period passes the period check.
    /// </summary>
    public static async Task<IResult> AddContractAsync(
        IContractService contracts,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contracts);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (ModelingBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        if (!OptionalGuidOf(root, "id", out var id, out var idError))
        {
            return Results.BadRequest(new { error = idError });
        }

        if (!OptionalGuidOf(root, "relationshipRef", out var relationshipRef, out var relationshipError))
        {
            return Results.BadRequest(new { error = relationshipError });
        }

        if (!RequiredDateOf(root, "validFrom", out var validFrom, out var fromDateError))
        {
            return Results.BadRequest(new { error = fromDateError });
        }

        if (!OptionalDateOf(root, "validTo", out var validTo, out var toDateError))
        {
            return Results.BadRequest(new { error = toDateError });
        }

        var autoRenew = (bool?)root["autoRenew"] ?? false;
        var renewalNoticeDays = (int?)root["renewalNoticeDays"];
        try
        {
            var contract = await contracts.AddContractAsync(new Contract(
                id ?? Guid.Empty,
                relationshipRef,
                (string?)root["termSchemaRef"],
                validFrom,
                validTo,
                autoRenew,
                renewalNoticeDays), cancellationToken);
            return Results.Ok(new
            {
                contract.Id,
                contract.RelationshipRef,
                contract.TermSchemaRef,
                contract.ValidFrom,
                contract.ValidTo,
                contract.AutoRenew,
                contract.RenewalNoticeDays,
            });
        }
        catch (InvalidOperationException ex)
        {
            return Unprocessable(ex);
        }
    }

    /// <summary>
    /// Serves the open obligations due on or before a day (default
    /// today), the register the M17 monitoring workflows act on.
    /// </summary>
    public static async Task<IResult> GetDueObligationsAsync(
        IContractService contracts,
        string? on,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contracts);

        if (!OptionalDayOf(on, out var day, out var error))
        {
            return Results.BadRequest(new { error });
        }

        var obligations = await contracts.FindDueObligationsAsync(day, cancellationToken);
        return Results.Ok(new
        {
            obligations = obligations.Select(obligation => new
            {
                obligation.ContractRef,
                obligation.ObligationType,
                obligation.DueOn,
                obligation.DueRule,
                obligation.Status,
            }),
        });
    }

    /// <summary>
    /// The stale-fields view: the registered copies of a source whose
    /// current values no longer match the source value (mismatch or
    /// unreported).
    /// </summary>
    public static async Task<IResult> FindStaleFieldsAsync(
        IDataOwnershipService ownership,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ownership);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (ModelingBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        var sourcePath = (string?)root["sourcePath"];
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return Results.BadRequest(new { error = "The 'sourcePath' is required." });
        }

        var copies = new List<DerivedCopy>();
        if (root["copies"] is JsonArray copyNodes)
        {
            foreach (var node in copyNodes)
            {
                if (node is not JsonObject copyNode
                    || (string?)copyNode["targetPath"] is not { } targetPath
                    || string.IsNullOrWhiteSpace(targetPath))
                {
                    return Results.BadRequest(
                        new { error = "Every copy needs a non-empty 'targetPath'." });
                }

                copies.Add(new DerivedCopy(targetPath, (string?)copyNode["targetValue"]));
            }
        }

        var stale = await ownership.FindStaleCopiesAsync(
            sourcePath, (string?)root["sourceValue"], copies, cancellationToken);
        return Results.Ok(new { stale });
    }

    /// <summary>
    /// Plans the propagation of a changed source field: the registered
    /// targets are returned and one outbox event per target is emitted
    /// for the idempotent consumers.
    /// </summary>
    public static async Task<IResult> PropagateAsync(
        IDataOwnershipService ownership,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ownership);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (ModelingBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        var sourcePath = (string?)root["sourcePath"];
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return Results.BadRequest(new { error = "The 'sourcePath' is required." });
        }

        var targets = await ownership.PropagateAsync(
            sourcePath, (string?)root["sourceValue"], cancellationToken);
        return Results.Ok(new
        {
            targets = targets.Select(target => new
            {
                target.SourcePath,
                target.TargetPath,
                target.Transform,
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
            throw new ModelingBodyException("The request body is not valid JSON.");
        }

        if (document is not JsonObject root)
        {
            throw new ModelingBodyException("The request body must be a JSON document.");
        }

        return root;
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

    /// <summary>
    /// Reads an optional ISO date property (null when absent or JSON
    /// null).
    /// </summary>
    private static bool OptionalDateOf(JsonObject root, string property, out DateOnly? value, out string? error)
    {
        var raw = (string?)root[property];
        if (raw is null)
        {
            value = null;
            error = null;
            return true;
        }

        if (DateOnly.TryParse(raw, CultureInfo.InvariantCulture, out var parsed))
        {
            value = parsed;
            error = null;
            return true;
        }

        value = null;
        error = $"The '{property}' property must be an ISO date (yyyy-MM-dd).";
        return false;
    }

    /// <summary>
    /// Parses an optional ISO date query parameter; null means today.
    /// </summary>
    private static bool OptionalDayOf(string? on, out DateOnly day, out string? error)
    {
        if (on is null)
        {
            day = DateOnly.FromDateTime(DateTime.UtcNow);
            error = null;
            return true;
        }

        if (DateOnly.TryParse(on, CultureInfo.InvariantCulture, out day))
        {
            error = null;
            return true;
        }

        error = "The 'on' query parameter must be an ISO date (yyyy-MM-dd).";
        return false;
    }

    private static IResult Unprocessable(InvalidOperationException exception)
        => Results.Json(
            new { error = exception.Message },
            statusCode: StatusCodes.Status422UnprocessableEntity);

    /// <summary>
    /// Raised when the request body is not a valid JSON object; mapped
    /// to 400 by the callers.
    /// </summary>
    private sealed class ModelingBodyException(string message) : Exception(message);
}
