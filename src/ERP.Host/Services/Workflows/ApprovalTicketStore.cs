using ERP.SharedKernel.Approvals;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// In-memory approval ticket store (TDS v3.0 section 6.7, milestone M17):
/// the ticket ledger behind the Elsa-backed IApprovalFlow. The M17 spike
/// keeps the ledger in memory next to Elsa's in-memory stores; a database
/// backed ledger is a rollout item
/// (docs/M17-Elsa-Spike-Report.md). Thread safe because the approval
/// endpoints and the workflow callbacks run in concurrent scopes.
/// </summary>
public sealed class ApprovalTicketStore
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, ApprovalTicket> _tickets = new();

    /// <summary>Creates and stores one pending ticket for the request.</summary>
    public ApprovalTicket Add(ApprovalRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var ticket = new ApprovalTicket(
            Guid.NewGuid(),
            request.Subject,
            request.TenantId,
            request.RequestedBy,
            request.Summary,
            ApprovalTicketStatus.Pending);
        lock (_gate)
        {
            _tickets[ticket.TicketId] = ticket;
        }

        return ticket;
    }

    /// <summary>Reads one ticket; false when the id is unknown.</summary>
    public bool TryGet(Guid ticketId, out ApprovalTicket ticket)
    {
        lock (_gate)
        {
            return _tickets.TryGetValue(ticketId, out ticket!);
        }
    }

    /// <summary>
    /// Attaches the workflow instance id once the approval run started, so
    /// the ticket, the evidence pack and the execution journal share one
    /// trace id.
    /// </summary>
    public ApprovalTicket AttachWorkflow(Guid ticketId, string workflowInstanceId)
    {
        ArgumentNullException.ThrowIfNull(workflowInstanceId);

        lock (_gate)
        {
            if (!_tickets.TryGetValue(ticketId, out var ticket))
            {
                throw new KeyNotFoundException($"no approval ticket '{ticketId}' exists");
            }

            ticket = ticket with { WorkflowInstanceId = workflowInstanceId };
            _tickets[ticketId] = ticket;
            return ticket;
        }
    }

    /// <summary>
    /// Records the human decision on a pending ticket. Deciding twice or
    /// deciding an unknown ticket is refused, never silently overwritten.
    /// </summary>
    public ApprovalTicket SetDecision(Guid ticketId, ApprovalDecision decision, string decidedBy)
    {
        if (string.IsNullOrWhiteSpace(decidedBy))
        {
            throw new InvalidOperationException("the approval decider must be non-empty");
        }

        lock (_gate)
        {
            if (!_tickets.TryGetValue(ticketId, out var ticket))
            {
                throw new KeyNotFoundException($"no approval ticket '{ticketId}' exists");
            }

            if (ticket.Status != ApprovalTicketStatus.Pending)
            {
                throw new InvalidOperationException($"approval ticket '{ticketId}' is already decided");
            }

            ticket = ticket with
            {
                Status = decision == ApprovalDecision.Approved
                    ? ApprovalTicketStatus.Approved
                    : ApprovalTicketStatus.Rejected,
                DecidedBy = decidedBy,
                DecidedAtUtc = DateTimeOffset.UtcNow
            };
            _tickets[ticketId] = ticket;
            return ticket;
        }
    }

    /// <summary>
    /// Lists the pending tickets; when a tenant is given, only that
    /// tenant's pending tickets.
    /// </summary>
    public IReadOnlyList<ApprovalTicket> ListPending(Guid? tenantId)
    {
        lock (_gate)
        {
            var pending = _tickets.Values
                .Where(ticket => ticket.Status == ApprovalTicketStatus.Pending);
            if (tenantId is not null)
            {
                pending = pending.Where(ticket => ticket.TenantId == tenantId);
            }

            return pending.OrderBy(ticket => ticket.TicketId).ToList();
        }
    }
}
