using Elsa.Workflows;
using Elsa.Workflows.Attributes;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Models;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// Spike blocking activity (TDS v3.0 section 6.7, milestone M17): blocks
/// until the decision table updated outbox event resumes the instance for
/// one tenant. The DecisionTableWorkflowTriggerHandler resumes the bookmark
/// through the typed stimulus overload (activity type plus event name and
/// tenant payload), which keeps a single review instance in flight per
/// tenant instead of starting one per event.
/// </summary>
[Activity("ErpLight", "Blocks until the decision table updated outbox event resumes it")]
public sealed class WaitOutboxEventActivity : Activity
{
    /// <summary>The outbox event name the bookmark waits for.</summary>
    public Input<string> EventName { get; set; } = default!;

    /// <summary>Tenant the bookmark is scoped to; empty means the shared base.</summary>
    public Input<string> TenantId { get; set; } = default!;

    protected override ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        var eventName = context.Get(EventName) ?? string.Empty;
        var tenantId = context.Get(TenantId) ?? string.Empty;

        context.AddExecutionLogEntry(
            "Info",
            $"Waiting for outbox event '{eventName}' for tenant '{tenantId}'.");
        context.CreateBookmark(new CreateBookmarkArgs
        {
            // The bookmark name is the activity type name, which is the
            // convention the runtime's typed resumer matches on.
            BookmarkName = ActivityTypeNameHelper.GenerateTypeName<WaitOutboxEventActivity>(),
            Stimulus = DecisionTableWorkflowTriggerHandler.StimulusPayload(eventName, tenantId),
            Callback = OnResumeAsync,
            AutoBurn = true,

            // Broadcast-style bookmark: the activity instance id must stay
            // out of the stimulus hash, because the outbox handler resumes
            // by event name plus tenant payload from outside the activity.
            IncludeActivityInstanceId = false
        });

        // Returning without completing leaves the activity blocked on the
        // bookmark; the workflow suspends until the outbox handler resumes
        // it.
        return ValueTask.CompletedTask;
    }

    private async ValueTask OnResumeAsync(ActivityExecutionContext context)
    {
        context.AddExecutionLogEntry("Info", "Outbox event received, resuming the decision table review.");
        await context.CompleteActivityAsync();
    }
}
