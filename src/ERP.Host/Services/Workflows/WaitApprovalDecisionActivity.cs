using Elsa.Extensions;
using Elsa.Workflows;
using Elsa.Workflows.Attributes;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Models;
using ERP.SharedKernel.Approvals;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// The approval human task (TDS v3.0 section 6.7, milestone M17): blocks
/// the approval workflow until a human decides the ticket through the
/// approval endpoints. The bookmark is keyed by the ticket id alone, and
/// the activity instance id stays out of the stimulus hash because the
/// ElsaApprovalFlow resumes by ticket id from outside the activity.
/// </summary>
[Activity("ErpLight", "Blocks until a human decides the approval ticket")]
public sealed class WaitApprovalDecisionActivity : Activity
{
    protected override ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        // The ticket id travels with the instance input the flow started
        // the run with; the bookmark waits for exactly that ticket.
        var ticketId = context.TryGetWorkflowInput<string>("ticketId", out var ticketIdInput)
            ? ticketIdInput
            : context.GetVariable<string>("ticketId") ?? string.Empty;

        context.AddExecutionLogEntry(
            "Info",
            $"Waiting for the approval decision on ticket {ticketId}.");
        context.CreateBookmark(new CreateBookmarkArgs
        {
            // The bookmark name is the activity type name, which is the
            // convention the runtime's typed resumer matches on.
            BookmarkName = ActivityTypeNameHelper.GenerateTypeName<WaitApprovalDecisionActivity>(),
            Stimulus = ElsaApprovalFlow.StimulusPayload(ticketId),
            Callback = OnResumeAsync,
            AutoBurn = true,

            // Broadcast-style bookmark: the flow resumes by ticket payload
            // from outside the activity, so the activity instance id must
            // stay out of the stimulus hash.
            IncludeActivityInstanceId = false
        });

        // Returning without completing leaves the activity blocked on the
        // bookmark; the workflow suspends until the decision resumes it.
        return ValueTask.CompletedTask;
    }

    private async ValueTask OnResumeAsync(ActivityExecutionContext context)
    {
        // The decision already landed in the ticket store when the flow
        // resumed the bookmark; the evidence entry mirrors it next to the
        // journal so the pack cross-checks the run.
        var store = context.GetRequiredService<ApprovalTicketStore>();
        var collector = context.GetRequiredService<WorkflowEvidenceCollector>();
        var ticketId = context.TryGetWorkflowInput<string>("ticketId", out var ticketIdInput)
            ? ticketIdInput
            : context.GetVariable<string>("ticketId") ?? string.Empty;

        ApprovalTicket? ticket = null;
        if (Guid.TryParse(ticketId, out var parsed))
        {
            if (store.TryGet(parsed, out var found))
            {
                ticket = found;
            }
        }

        var status = ticket?.Status.ToString() ?? "unknown";
        var decidedBy = ticket?.DecidedBy ?? "unknown";
        context.AddExecutionLogEntry(
            "Info",
            $"Approval decided: ticket {ticketId} {status} by {decidedBy}.");
        collector.Record(new WorkflowEvidenceEntry(
            context.WorkflowExecutionContext.Id,
            ticket?.TenantId?.ToString() ?? string.Empty,
            "approval-decided",
            $"ticket {ticketId} {status} by {decidedBy}",
            DateTimeOffset.UtcNow));

        await context.CompleteActivityAsync();
    }
}
