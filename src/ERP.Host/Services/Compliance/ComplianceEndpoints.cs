using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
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
    /// Registers an incident with its computed NIS2 clock (and DORA
    /// clock when classified) and records the registration in the audit
    /// store.
    /// </summary>
    public static async Task<IResult> RegisterIncidentAsync(
        IIncidentService incidents,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(incidents);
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
        var title = (string?)root["title"];
        var severity = (string?)root["severity"];
        if (string.IsNullOrWhiteSpace(module) || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(severity))
        {
            return Results.BadRequest(
                new { error = "The 'module', 'title' and 'severity' properties are required." });
        }

        if (!RequiredDateOf(root, "detectedOn", out var detectedOn, out var dateError))
        {
            return Results.BadRequest(new { error = dateError });
        }

        if (!OptionalGuidOf(root, "tenantId", out var tenantId, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var registeredBy = (string?)root["registeredBy"];
        if (string.IsNullOrWhiteSpace(registeredBy))
        {
            return Results.BadRequest(new { error = "The 'registeredBy' property is required." });
        }

        try
        {
            var incident = await incidents.RegisterIncidentAsync(
                module, title, severity, detectedOn, (string?)root["description"],
                tenantId, (string?)root["doraClassification"], registeredBy, cancellationToken);
            return Results.Ok(new
            {
                incident.Id,
                incident.TenantId,
                incident.Module,
                incident.Title,
                incident.Severity,
                incident.DetectedOn,
                incident.Description,
                incident.EarlyWarningDueOn,
                incident.NotificationDueOn,
                incident.FinalReportDueOn,
                incident.Nis2Status,
                incident.DoraClassification,
                incident.DoraStatus,
                incident.DoraReportDueOn,
                incident.RegisteredBy,
            });
        }
        catch (InvalidOperationException ex)
        {
            return Unprocessable(ex.Message);
        }
    }

    /// <summary>
    /// Lists incidents; a tenant id lists only that tenant's incidents.
    /// </summary>
    public static async Task<IResult> ListIncidentsAsync(
        IIncidentService incidents,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(incidents);

        if (!OptionalTenantOf(tenantId, out var tenant, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var rows = await incidents.ListIncidentsAsync(tenant, cancellationToken);
        return Results.Ok(new
        {
            incidents = rows.Select(incident => new
            {
                incident.Id,
                incident.TenantId,
                incident.Module,
                incident.Title,
                incident.Severity,
                incident.DetectedOn,
                incident.Nis2Status,
                incident.DoraClassification,
                incident.DoraStatus,
            }),
        });
    }

    /// <summary>
    /// Lists the overdue reporting steps per regulation (the first
    /// pending NIS2 step past its due day plus the pending DORA
    /// initial notification).
    /// </summary>
    public static async Task<IResult> ListOverdueAsync(
        IIncidentService incidents,
        string? on,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(incidents);

        if (!OptionalDayOf(on, out var today, out var dayError))
        {
            return Results.BadRequest(new { error = dayError });
        }

        if (!OptionalTenantOf(tenantId, out var tenant, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var overdue = await incidents.ListOverdueAsync(today, tenant, cancellationToken);
        return Results.Ok(new
        {
            overdue = overdue.Select(item => new
            {
                item.Incident.Id,
                item.Incident.Title,
                item.Incident.Nis2Status,
                item.DueStep,
                item.DueOn,
            }),
        });
    }

    /// <summary>
    /// Marks one NIS2 reporting step as sent; the steps must be sent in
    /// order.
    /// </summary>
    public static async Task<IResult> MarkNis2ReportedAsync(
        IIncidentService incidents,
        Guid incidentId,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(incidents);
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

        var step = (string?)root["step"];
        if (string.IsNullOrWhiteSpace(step))
        {
            return Results.BadRequest(new { error = "The 'step' property is required." });
        }

        var by = (string?)root["by"];
        if (string.IsNullOrWhiteSpace(by))
        {
            return Results.BadRequest(new { error = "The 'by' property is required." });
        }

        try
        {
            var incident = await incidents.MarkNis2ReportedAsync(incidentId, step, by, cancellationToken);
            return Results.Ok(new { incident.Id, incident.Nis2Status });
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Unprocessable(ex.Message);
        }
        catch (ArgumentException ex)
        {
            return Unprocessable(ex.Message);
        }
    }

    /// <summary>
    /// Marks the DORA initial notification as sent.
    /// </summary>
    public static async Task<IResult> MarkDoraReportedAsync(
        IIncidentService incidents,
        Guid incidentId,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(incidents);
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

        var by = (string?)root["by"];
        if (string.IsNullOrWhiteSpace(by))
        {
            return Results.BadRequest(new { error = "The 'by' property is required." });
        }

        try
        {
            var incident = await incidents.MarkDoraReportedAsync(incidentId, by, cancellationToken);
            return Results.Ok(new { incident.Id, incident.DoraStatus });
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Unprocessable(ex.Message);
        }
    }

    /// <summary>
    /// Adds a module risk register entry with its control status.
    /// </summary>
    public static async Task<IResult> AddRiskEntryAsync(
        IRiskRegisterService risks,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(risks);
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
        var riskCode = (string?)root["riskCode"];
        var description = (string?)root["description"];
        if (string.IsNullOrWhiteSpace(module) || string.IsNullOrWhiteSpace(riskCode) || string.IsNullOrWhiteSpace(description))
        {
            return Results.BadRequest(
                new { error = "The 'module', 'riskCode' and 'description' properties are required." });
        }

        if (!OptionalGuidOf(root, "tenantId", out var tenantId, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        try
        {
            var entry = await risks.AddRiskEntryAsync(
                module, riskCode, description, (string?)root["controlStatus"] ?? "planned", tenantId, cancellationToken);
            return Results.Ok(new
            {
                entry.Id,
                entry.TenantId,
                entry.Module,
                entry.RiskCode,
                entry.Description,
                entry.ControlStatus,
            });
        }
        catch (InvalidOperationException ex)
        {
            return Unprocessable(ex.Message);
        }
    }

    /// <summary>
    /// Lists the module risk register entries.
    /// </summary>
    public static async Task<IResult> ListRiskEntriesAsync(
        IRiskRegisterService risks,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(risks);

        if (!OptionalTenantOf(tenantId, out var tenant, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var entries = await risks.ListRiskEntriesAsync(tenant, cancellationToken);
        return Results.Ok(new
        {
            entries = entries.Select(entry => new
            {
                entry.Id,
                entry.TenantId,
                entry.Module,
                entry.RiskCode,
                entry.Description,
                entry.ControlStatus,
            }),
        });
    }

    /// <summary>
    /// Records one control self-assessment with its evidence payload.
    /// </summary>
    public static async Task<IResult> AddControlAssessmentAsync(
        IRiskRegisterService risks,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(risks);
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
        var controlName = (string?)root["controlName"];
        var status = (string?)root["status"];
        if (string.IsNullOrWhiteSpace(module) || string.IsNullOrWhiteSpace(controlName) || string.IsNullOrWhiteSpace(status))
        {
            return Results.BadRequest(
                new { error = "The 'module', 'controlName' and 'status' properties are required." });
        }

        if (!RequiredDateOf(root, "assessedOn", out var assessedOn, out var dateError))
        {
            return Results.BadRequest(new { error = dateError });
        }

        var assessedBy = (string?)root["assessedBy"];
        if (string.IsNullOrWhiteSpace(assessedBy))
        {
            return Results.BadRequest(new { error = "The 'assessedBy' property is required." });
        }

        if (!OptionalGuidOf(root, "tenantId", out var tenantId, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        try
        {
            var assessment = await risks.AssessControlAsync(
                module, controlName, status, assessedOn, assessedBy,
                (string?)root["evidence"], tenantId, cancellationToken);
            return Results.Ok(new
            {
                assessment.Id,
                assessment.TenantId,
                assessment.Module,
                assessment.ControlName,
                assessment.Status,
                assessment.AssessedOn,
                assessment.AssessedBy,
            });
        }
        catch (ArgumentException ex)
        {
            return Unprocessable(ex.Message);
        }
    }

    /// <summary>
    /// Lists the control self-assessments newest first.
    /// </summary>
    public static async Task<IResult> ListControlAssessmentsAsync(
        IRiskRegisterService risks,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(risks);

        if (!OptionalTenantOf(tenantId, out var tenant, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var assessments = await risks.ListAssessmentsAsync(tenant, cancellationToken);
        return Results.Ok(new
        {
            assessments = assessments.Select(assessment => new
            {
                assessment.Id,
                assessment.TenantId,
                assessment.Module,
                assessment.ControlName,
                assessment.Status,
                assessment.AssessedOn,
                assessment.AssessedBy,
            }),
        });
    }

    /// <summary>
    /// Adds one ICT third-party service to the DORA register of
    /// information; a linked contract must exist in the M16 register.
    /// </summary>
    public static async Task<IResult> AddIctServiceAsync(
        IIctRegisterService ict,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ict);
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

        var provider = (string?)root["provider"];
        var serviceDescription = (string?)root["serviceDescription"];
        var criticality = (string?)root["criticality"];
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(serviceDescription)
            || string.IsNullOrWhiteSpace(criticality))
        {
            return Results.BadRequest(
                new { error = "The 'provider', 'serviceDescription' and 'criticality' properties are required." });
        }

        if (!OptionalGuidOf(root, "contractRef", out var contractRef, out var contractError))
        {
            return Results.BadRequest(new { error = contractError });
        }

        if (!OptionalGuidOf(root, "tenantId", out var tenantId, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        try
        {
            var service = await ict.AddServiceAsync(
                provider, serviceDescription, criticality, contractRef,
                (string?)root["contractClauses"], tenantId, cancellationToken);
            return Results.Ok(new
            {
                service.Id,
                service.TenantId,
                service.Provider,
                service.ServiceDescription,
                service.Criticality,
                service.ContractRef,
                service.ContractClausesJson,
            });
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return Unprocessable(ex.Message);
        }
    }

    /// <summary>
    /// Lists the registered ICT third-party services.
    /// </summary>
    public static async Task<IResult> ListIctServicesAsync(
        IIctRegisterService ict,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ict);

        if (!OptionalTenantOf(tenantId, out var tenant, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var services = await ict.ListServicesAsync(tenant, cancellationToken);
        return Results.Ok(new
        {
            services = services.Select(service => new
            {
                service.Id,
                service.TenantId,
                service.Provider,
                service.ServiceDescription,
                service.Criticality,
                service.ContractRef,
            }),
        });
    }

    /// <summary>
    /// Registers one AI capability with its tier, transparency artifact
    /// and evaluation record; prohibited tiers are refused.
    /// </summary>
    public static async Task<IResult> RegisterAiCapabilityAsync(
        IAiRegisterService ai,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ai);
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

        var capability = (string?)root["capability"];
        var tier = (string?)root["tier"];
        if (string.IsNullOrWhiteSpace(capability) || string.IsNullOrWhiteSpace(tier))
        {
            return Results.BadRequest(
                new { error = "The 'capability' and 'tier' properties are required." });
        }

        if (!OptionalGuidOf(root, "tenantId", out var tenantId, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        try
        {
            var entry = await ai.RegisterCapabilityAsync(
                capability, tier, (string?)root["transparencyArtifactRef"],
                (string?)root["evaluationRecord"], tenantId, cancellationToken);
            return Results.Ok(new
            {
                entry.Id,
                entry.TenantId,
                entry.Capability,
                entry.Tier,
                entry.TransparencyArtifactRef,
                entry.EvaluationRecordJson,
            });
        }
        catch (InvalidOperationException ex)
        {
            return Unprocessable(ex.Message);
        }
        catch (ArgumentException ex)
        {
            return Unprocessable(ex.Message);
        }
    }

    /// <summary>
    /// Lists the registered AI capabilities.
    /// </summary>
    public static async Task<IResult> ListAiCapabilitiesAsync(
        IAiRegisterService ai,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ai);

        if (!OptionalTenantOf(tenantId, out var tenant, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var entries = await ai.ListAsync(tenant, cancellationToken);
        return Results.Ok(new
        {
            entries = entries.Select(entry => new
            {
                entry.Id,
                entry.TenantId,
                entry.Capability,
                entry.Tier,
                entry.TransparencyArtifactRef,
            }),
        });
    }

    /// <summary>
    /// Generates the compliance pack export: one JSON document
    /// bundling the data map, retention table, legal holds, erasure
    /// evidence, the NIS2/DORA registers, the AI register and the
    /// audit summary, delivered as a file download.
    /// </summary>
    public static async Task<IResult> ExportPackAsync(
        ICompliancePackService packs,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packs);

        if (!OptionalTenantOf(tenantId, out var tenant, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var pack = await packs.GenerateAsync(tenant, cancellationToken);
        var json = JsonSerializer.Serialize(
            pack,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                Converters = { new JsonStringEnumConverter() },
            });
        return Results.File(
            System.Text.Encoding.UTF8.GetBytes(json),
            "application/json",
            "erplight-compliance-pack.json");
    }

    /// <summary>
    /// Records one DORA resilience-testing result with its findings
    /// payload; every recording lands in the audit store.
    /// </summary>
    public static async Task<IResult> RecordResilienceTestAsync(
        IResilienceTestService tests,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tests);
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
        var scenarioName = (string?)root["scenarioName"];
        var outcome = (string?)root["outcome"];
        if (string.IsNullOrWhiteSpace(module) || string.IsNullOrWhiteSpace(scenarioName)
            || string.IsNullOrWhiteSpace(outcome))
        {
            return Results.BadRequest(
                new { error = "The 'module', 'scenarioName' and 'outcome' properties are required." });
        }

        if (!RequiredDateOf(root, "testedOn", out var testedOn, out var dateError))
        {
            return Results.BadRequest(new { error = dateError });
        }

        var testedBy = (string?)root["testedBy"];
        if (string.IsNullOrWhiteSpace(testedBy))
        {
            return Results.BadRequest(new { error = "The 'testedBy' property is required." });
        }

        if (!OptionalGuidOf(root, "tenantId", out var tenantId, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        try
        {
            var test = await tests.RecordTestAsync(
                module, scenarioName, outcome, testedOn, testedBy,
                (string?)root["findings"], tenantId, cancellationToken);
            return Results.Ok(new
            {
                test.Id,
                test.TenantId,
                test.Module,
                test.ScenarioName,
                test.Outcome,
                test.TestedOn,
                test.TestedBy,
                test.FindingsJson,
            });
        }
        catch (ArgumentException ex)
        {
            return Unprocessable(ex.Message);
        }
    }

    /// <summary>
    /// Lists the resilience-testing records, newest test day first.
    /// </summary>
    public static async Task<IResult> ListResilienceTestsAsync(
        IResilienceTestService tests,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tests);

        if (!OptionalTenantOf(tenantId, out var tenant, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var rows = await tests.ListTestsAsync(tenant, cancellationToken);
        return Results.Ok(new
        {
            tests = rows.Select(test => new
            {
                test.Id,
                test.TenantId,
                test.Module,
                test.ScenarioName,
                test.Outcome,
                test.TestedOn,
                test.TestedBy,
            }),
        });
    }

    /// <summary>
    /// Generates the DORA register export: one JSON document bundling
    /// the ICT risk register, the register of ICT services, the
    /// DORA-classified incidents with their pending initial
    /// notifications and the resilience-testing records, delivered as
    /// a file download.
    /// </summary>
    public static async Task<IResult> ExportDoraRegisterAsync(
        IDoraRegisterService dora,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dora);

        if (!OptionalTenantOf(tenantId, out var tenant, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var register = await dora.GenerateAsync(tenant, cancellationToken);
        var json = JsonSerializer.Serialize(
            register,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                Converters = { new JsonStringEnumConverter() },
            });
        return Results.File(
            System.Text.Encoding.UTF8.GetBytes(json),
            "application/json",
            "erplight-dora-register.json");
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
    /// Reads an optional 'on' query parameter (defaults to today in UTC);
    /// a present but malformed value is an error.
    /// </summary>
    private static bool OptionalDayOf(string? raw, out DateOnly day, out string? error)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            day = DateOnly.FromDateTime(DateTime.UtcNow);
            error = null;
            return true;
        }

        if (DateOnly.TryParse(raw, CultureInfo.InvariantCulture, out day))
        {
            error = null;
            return true;
        }

        day = default;
        error = "The 'on' query parameter must be an ISO date (yyyy-MM-dd).";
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
