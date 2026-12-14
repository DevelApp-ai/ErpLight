using Elsa.Common.Models;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Runtime.Options;
using ERP.SharedKernel.Approvals;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// The Elsa-backed IApprovalFlow implementation (TDS v3.0 section 6.7,
/// milestone M17): requesting an approval creates a pending ticket in the
/// store and starts the approval workflow carrying the human task;
/// deciding updates the ticket and resumes the blocked run through the
/// typed bookmark stimulus, so the ticket, the evidence pack and the
/// execution journal share one trace. The seam in SharedKernel stays
/// engine-free; this implementation is only registered while
/// Workflows:Enabled is on.
/// </summary>
public sealed class ElsaApprovalFlow : IApprovalFlow
{
    private readonly ApprovalTicketStore _store;
    private readonly WorkflowEvidenceCollector _evidence;
    private readonly IWorkflowRuntime _workflowRuntime;
    private readonly IWorkflowResumer _workflowResumer;
    private readonly ILogger<ElsaApprovalFlow> _logger;

    public ElsaApprovalFlow(
        ApprovalTicketStore store,
        WorkflowEvidenceCollector evidence,
        IWorkflowRuntime workflowRuntime,
        IWorkflowResumer workflowResumer,
        ILogger<ElsaApprovalFlow> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _evidence = evidence ?? throw new ArgumentNullException(nameof(evidence));
        _workflowRuntime = workflowRuntime ?? throw new ArgumentNullException(nameof(workflowRuntime));
        _workflowResumer = workflowResumer ?? throw new ArgumentNullException(nameof(workflowResumer));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<ApprovalTicket> RequestAsync(
        ApprovalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Subject))
        {
            throw new InvalidOperationException("the approval subject must be non-empty");
        }

        // The ticket exists before the run starts, so even a run that
        // never reaches its bookmark leaves a pending, decidable ticket.
        var ticket = _store.Add(request);

        var client = await _workflowRuntime.CreateClientAsync();
        var result = await client.CreateAndRunInstanceAsync(new CreateAndRunWorkflowInstanceRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(
                ApprovalFlowWorkflowBuilder.DefinitionId,
                VersionOptions.Latest),
            Input = new Dictionary<string, object>
            {
                ["ticketId"] = ticket.TicketId.ToString(),
                ["subject"] = ticket.Subject,
                ["tenantId"] = ticket.TenantId?.ToString() ?? string.Empty,
                ["requestedBy"] = ticket.RequestedBy
            },
            CorrelationId = $"approval:{ticket.TicketId}"
        });

        // The run id ties the ticket to the evidence pack entry and the
        // execution journal, so the human task is traceable end to end.
        ticket = _store.AttachWorkflow(ticket.TicketId, result.WorkflowInstanceId);
        _evidence.Record(new WorkflowEvidenceEntry(
            result.WorkflowInstanceId,
            ticket.TenantId?.ToString() ?? string.Empty,
            "approval-requested",
            $"approval requested: {ticket.Subject}",
            DateTimeOffset.UtcNow));

        _logger.LogInformation(
            "Approvals: ticket {TicketId} ({Subject}) requested by {RequestedBy}, workflow instance {InstanceId}.",
            ticket.TicketId, ticket.Subject, ticket.RequestedBy, result.WorkflowInstanceId);
        return ticket;
    }

    /// <inheritdoc />
    public async Task<ApprovalTicket> DecideAsync(
        Guid ticketId,
        ApprovalDecision decision,
        string decidedBy,
        CancellationToken cancellationToken = default)
    {
        // The store guards the lifecycle: unknown tickets and second
        // decisions are refused before anything resumes.
        var ticket = _store.SetDecision(ticketId, decision, decidedBy);

        // The decision lands in the store first so the resumed activity
        // records what actually happened; the resume input replaces the
        // start input in the resumed context, so it carries the ticket id
        // the activity re-reads, next to the decision for the journal.
        var resumed = await _workflowResumer.ResumeAsync<WaitApprovalDecisionActivity>(
            StimulusPayload(ticketId.ToString()),
            new ResumeBookmarkOptions
            {
                Input = new Dictionary<string, object>
                {
                    ["ticketId"] = ticketId.ToString(),
                    ["decision"] = decision.ToString(),
                    ["decidedBy"] = decidedBy
                }
            },
            cancellationToken);
        if (!resumed.Any())
        {
            // The decision stands even when no run is blocked on the
            // bookmark (e.g. the run never started); the ticket is the
            // ledger, the workflow is the orchestration.
            _logger.LogWarning(
                "Approvals: ticket {TicketId} decided {Decision} but no workflow instance was waiting on it.",
                ticketId, decision);
        }

        _logger.LogInformation(
            "Approvals: ticket {TicketId} decided {Decision} by {DecidedBy}.",
            ticketId, decision, decidedBy);
        return ticket;
    }

    /// <inheritdoc />
    public Task<ApprovalTicket> GetAsync(
        Guid ticketId,
        CancellationToken cancellationToken = default)
    {
        if (!_store.TryGet(ticketId, out var ticket))
        {
            throw new KeyNotFoundException($"no approval ticket '{ticketId}' exists");
        }

        return Task.FromResult(ticket);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ApprovalTicket>> ListPendingAsync(
        Guid? tenantId = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult(_store.ListPending(tenantId));

    /// <summary>
    /// Builds the bookmark stimulus payload for one ticket. Shared with
    /// the blocking activity so bookmark creation and resume compute the
    /// same stimulus hash.
    /// </summary>
    public static IDictionary<string, object> StimulusPayload(string ticketId)
    {
        return new Dictionary<string, object>
        {
            ["TicketId"] = ticketId
        };
    }
}
