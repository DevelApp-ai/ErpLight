using System.Text.Json;
using System.Text.Json.Nodes;
using ERP.SharedKernel.Approvals;
using Microsoft.AspNetCore.Http;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// The approval human task HTTP surface (TDS v3.0 section 6.7, milestone
/// M17): request an approval, read one ticket, list pending tickets, and
/// record the human decision. The endpoints sit on the SharedKernel
/// IApprovalFlow seam, so they stay engine-free and only map the contract
/// to HTTP. The 200/422/404/400 mapping mirrors the rules and modeling
/// surfaces: refusals are 422, unknown tickets are 404, malformed bodies
/// are 400.
/// </summary>
public static class ApprovalEndpoints
{
    /// <summary>
    /// Requests an approval: the body carries the subject, the optional
    /// tenant, the requester and an optional summary for the decider.
    /// </summary>
    public static async Task<IResult> RequestApprovalAsync(
        IApprovalFlow approvals,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(approvals);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (ApprovalBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        var subject = (string?)root["subject"];
        if (string.IsNullOrWhiteSpace(subject))
        {
            return Results.BadRequest(new { error = "The 'subject' property is required." });
        }

        if (!OptionalGuidOf(root, "tenantId", out var tenantId, out var tenantError))
        {
            return Results.BadRequest(new { error = tenantError });
        }

        var requestedBy = (string?)root["requestedBy"] ?? string.Empty;
        var summary = (string?)root["summary"];
        try
        {
            var ticket = await approvals.RequestAsync(
                new ApprovalRequest(subject, tenantId, requestedBy, summary),
                cancellationToken);
            return Results.Ok(TicketBody(ticket));
        }
        catch (InvalidOperationException ex)
        {
            return Results.Json(
                new { error = ex.Message },
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }
    }

    /// <summary>Reads one approval ticket by id.</summary>
    public static async Task<IResult> GetApprovalAsync(
        IApprovalFlow approvals,
        Guid ticketId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(approvals);

        try
        {
            var ticket = await approvals.GetAsync(ticketId, cancellationToken);
            return Results.Ok(TicketBody(ticket));
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Lists the pending tickets, optionally scoped to one tenant by the
    /// query parameter.
    /// </summary>
    public static async Task<IResult> ListPendingApprovalsAsync(
        IApprovalFlow approvals,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(approvals);

        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            if (!Guid.TryParse(tenantId, out var scope))
            {
                return Results.BadRequest(new { error = "The 'tenantId' query parameter must be a GUID." });
            }

            var scoped = await approvals.ListPendingAsync(scope, cancellationToken);
            return Results.Ok(new { tickets = scoped.Select(TicketBody) });
        }

        var pending = await approvals.ListPendingAsync(null, cancellationToken);
        return Results.Ok(new { tickets = pending.Select(TicketBody) });
    }

    /// <summary>
    /// Records the human decision on a ticket: the body carries the
    /// decision ("approved" or "rejected") and the decider.
    /// </summary>
    public static async Task<IResult> DecideApprovalAsync(
        IApprovalFlow approvals,
        Guid ticketId,
        Stream body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(approvals);
        ArgumentNullException.ThrowIfNull(body);

        JsonObject root;
        try
        {
            root = await ParseObjectAsync(body, cancellationToken);
        }
        catch (ApprovalBodyException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        if (!DecisionOf(root, out var decision, out var decisionError))
        {
            return Results.BadRequest(new { error = decisionError });
        }

        var decidedBy = (string?)root["decidedBy"];
        if (string.IsNullOrWhiteSpace(decidedBy))
        {
            return Results.BadRequest(new { error = "The 'decidedBy' property is required." });
        }

        try
        {
            var ticket = await approvals.DecideAsync(ticketId, decision, decidedBy, cancellationToken);
            return Results.Ok(TicketBody(ticket));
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

    private static object TicketBody(ApprovalTicket ticket)
        => new
        {
            ticketId = ticket.TicketId,
            subject = ticket.Subject,
            tenantId = ticket.TenantId,
            requestedBy = ticket.RequestedBy,
            summary = ticket.Summary,
            status = ticket.Status.ToString().ToLowerInvariant(),
            decidedBy = ticket.DecidedBy,
            decidedAtUtc = ticket.DecidedAtUtc,
            workflowInstanceId = ticket.WorkflowInstanceId,
        };

    private static bool DecisionOf(JsonObject root, out ApprovalDecision decision, out string? error)
    {
        var raw = (string?)root["decision"];
        if (string.Equals(raw, "approved", StringComparison.OrdinalIgnoreCase))
        {
            decision = ApprovalDecision.Approved;
            error = null;
            return true;
        }

        if (string.Equals(raw, "rejected", StringComparison.OrdinalIgnoreCase))
        {
            decision = ApprovalDecision.Rejected;
            error = null;
            return true;
        }

        decision = ApprovalDecision.Approved;
        error = "The 'decision' property must be 'approved' or 'rejected'.";
        return false;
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
            throw new ApprovalBodyException("The request body is not valid JSON.");
        }

        if (node is not JsonObject root)
        {
            throw new ApprovalBodyException("The request body must be a JSON document.");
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
    private sealed class ApprovalBodyException(string message) : Exception(message);
}
