namespace ERP.SharedKernel.Approvals;

/// <summary>
/// The decision a human made on an approval ticket (TDS v3.0 section
/// 6.7, milestone M17).
/// </summary>
public enum ApprovalDecision
{
    /// <summary>The ticket was approved.</summary>
    Approved,

    /// <summary>The ticket was rejected.</summary>
    Rejected
}

/// <summary>
/// The lifecycle state of an approval ticket (TDS v3.0 section 6.7,
/// milestone M17): a ticket starts pending and ends decided, exactly
/// once.
/// </summary>
public enum ApprovalTicketStatus
{
    /// <summary>Awaiting the human decision.</summary>
    Pending,

    /// <summary>The human approved the ticket.</summary>
    Approved,

    /// <summary>The human rejected the ticket.</summary>
    Rejected
}

/// <summary>
/// One approval request (TDS v3.0 section 6.7, milestone M17): the
/// subject awaiting a human decision, the tenant it belongs to, who
/// asked, and an optional summary for the decider.
/// </summary>
/// <param name="Subject">What awaits approval, e.g. "publish discount table v3".</param>
/// <param name="TenantId">The tenant the approval belongs to; null means the shared base.</param>
/// <param name="RequestedBy">Who or what requested the approval, e.g. a user or service name.</param>
/// <param name="Summary">An optional human readable summary for the decider.</param>
public sealed record ApprovalRequest(
    string Subject,
    Guid? TenantId = null,
    string RequestedBy = "",
    string? Summary = null);

/// <summary>
/// An approval ticket (TDS v3.0 section 6.7, milestone M17): the
/// request plus its lifecycle state. The workflow instance id ties the
/// ticket to the engine run that carries the human task, so the evidence
/// pack and the execution journal can be read next to the ticket.
/// </summary>
/// <param name="TicketId">The ticket id.</param>
/// <param name="Subject">What awaits approval.</param>
/// <param name="TenantId">The tenant the approval belongs to; null means the shared base.</param>
/// <param name="RequestedBy">Who or what requested the approval.</param>
/// <param name="Summary">The optional summary for the decider.</param>
/// <param name="Status">The lifecycle status.</param>
/// <param name="DecidedBy">Who decided; null while pending.</param>
/// <param name="DecidedAtUtc">When the decision landed; null while pending.</param>
/// <param name="WorkflowInstanceId">The engine run carrying the human task; null before the run starts.</param>
public sealed record ApprovalTicket(
    Guid TicketId,
    string Subject,
    Guid? TenantId,
    string RequestedBy,
    string? Summary,
    ApprovalTicketStatus Status,
    string? DecidedBy = null,
    DateTimeOffset? DecidedAtUtc = null,
    string? WorkflowInstanceId = null);

/// <summary>
/// The approval seam (TDS v3.0 section 6.7, milestone M17): SharedKernel
/// code and plugins request, decide and read approvals through this
/// interface, free of any workflow engine dependency. The M17 host
/// implements it over Elsa behind the Workflows:Enabled convention; the
/// hand-rolled fallback the spike report keeps open would be an outbox
/// consumer behind the same seam, so callers never change either way.
/// </summary>
public interface IApprovalFlow
{
    /// <summary>
    /// Requests an approval: creates a pending ticket and starts the
    /// approval flow carrying the human task.
    /// </summary>
    /// <param name="request">The approval request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The pending ticket, with the workflow instance id once the run started.</returns>
    /// <exception cref="InvalidOperationException">When the request is malformed, e.g. a blank subject.</exception>
    Task<ApprovalTicket> RequestAsync(
        ApprovalRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a human decision on a pending ticket and completes the
    /// flow that carries the human task. A ticket is decided exactly
    /// once.
    /// </summary>
    /// <param name="ticketId">The ticket to decide.</param>
    /// <param name="decision">The human decision.</param>
    /// <param name="decidedBy">Who made the decision.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The decided ticket.</returns>
    /// <exception cref="KeyNotFoundException">When no ticket exists for the id.</exception>
    /// <exception cref="InvalidOperationException">When the ticket is already decided or the decider is blank.</exception>
    Task<ApprovalTicket> DecideAsync(
        Guid ticketId,
        ApprovalDecision decision,
        string decidedBy,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads one ticket by id.
    /// </summary>
    /// <param name="ticketId">The ticket id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The ticket.</returns>
    /// <exception cref="KeyNotFoundException">When no ticket exists for the id.</exception>
    Task<ApprovalTicket> GetAsync(
        Guid ticketId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the pending tickets, optionally scoped to one tenant.
    /// </summary>
    /// <param name="tenantId">The tenant scope; null lists pending tickets of every tenant.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The pending tickets.</returns>
    Task<IReadOnlyList<ApprovalTicket>> ListPendingAsync(
        Guid? tenantId = null,
        CancellationToken cancellationToken = default);
}
