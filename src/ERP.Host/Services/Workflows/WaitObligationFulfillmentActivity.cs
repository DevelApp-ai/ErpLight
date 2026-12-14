using Elsa.Extensions;
using Elsa.Workflows;
using Elsa.Workflows.Attributes;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Models;
using ERP.SharedKernel.Legal;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// The obligation fulfillment human task (TDS v3.0 section 6.7, milestone
/// M17): blocks the obligation monitoring workflow until a human
/// confirms the fulfillment through the obligation endpoints. The
/// bookmark is keyed by the obligation id alone, and the activity
/// instance id stays out of the stimulus hash because the
/// ElsaObligationFlow resumes by obligation id from outside the activity.
/// </summary>
[Activity("ErpLight", "Blocks until a human confirms the obligation fulfillment")]
public sealed class WaitObligationFulfillmentActivity : Activity
{
    protected override ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        // The obligation id travels with the instance input the flow
        // started the run with; the bookmark waits for exactly that
        // obligation.
        var obligationId = context.TryGetWorkflowInput<string>("obligationId", out var obligationIdInput)
            ? obligationIdInput
            : context.GetVariable<string>("obligationId") ?? string.Empty;

        context.AddExecutionLogEntry(
            "Info",
            $"Waiting for the fulfillment of obligation {obligationId}.");
        context.CreateBookmark(new CreateBookmarkArgs
        {
            // The bookmark name is the activity type name, which is the
            // convention the runtime's typed resumer matches on.
            BookmarkName = ActivityTypeNameHelper.GenerateTypeName<WaitObligationFulfillmentActivity>(),
            Stimulus = ElsaObligationFlow.StimulusPayload(obligationId),
            Callback = OnResumeAsync,
            AutoBurn = true,

            // Broadcast-style bookmark: the flow resumes by obligation
            // payload from outside the activity, so the activity instance
            // id must stay out of the stimulus hash.
            IncludeActivityInstanceId = false
        });

        // Returning without completing leaves the activity blocked on the
        // bookmark; the workflow suspends until the fulfillment resumes it.
        return ValueTask.CompletedTask;
    }

    private async ValueTask OnResumeAsync(ActivityExecutionContext context)
    {
        // The confirmation already landed in the register and the watch
        // store when the flow resumed the bookmark; the resume input
        // carries the obligation id back because on resume the resume
        // input replaces the start input in the resumed context.
        var store = context.GetRequiredService<ObligationWatchStore>();
        var collector = context.GetRequiredService<WorkflowEvidenceCollector>();
        var obligationId = context.TryGetWorkflowInput<string>("obligationId", out var obligationIdInput)
            ? obligationIdInput
            : context.GetVariable<string>("obligationId") ?? string.Empty;

        ObligationWatch? watch = null;
        if (Guid.TryParse(obligationId, out var parsed))
        {
            if (store.TryGet(parsed, out var found))
            {
                watch = found;
            }
        }

        var status = watch?.Status.ToString() ?? "unknown";
        var fulfilledBy = watch?.FulfilledBy ?? "unknown";
        context.AddExecutionLogEntry(
            "Info",
            $"Obligation fulfilled: {obligationId} {status} by {fulfilledBy}.");
        collector.Record(new WorkflowEvidenceEntry(
            context.WorkflowExecutionContext.Id,
            watch?.TenantId?.ToString() ?? string.Empty,
            "obligation-fulfilled",
            $"obligation {obligationId} {status} by {fulfilledBy}",
            DateTimeOffset.UtcNow));

        await context.CompleteActivityAsync();
    }
}
