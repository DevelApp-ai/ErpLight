using Elsa.Workflows;
using Elsa.Workflows.Attributes;
using Elsa.Workflows.Models;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// Spike activity (TDS v3.0 section 6.7, milestone M17): records one entry
/// in the in-process evidence pack and mirrors it into the Elsa execution
/// journal, so the M17 evidence pack pairs the journal with an observable
/// side effect. Completes immediately after recording.
/// </summary>
[Activity("ErpLight", "Records a workflow evidence entry for the M17 spike")]
public sealed class RecordEvidenceActivity : Activity
{
    /// <summary>Evidence event name, e.g. "table-review-started".</summary>
    public Input<string> EventName { get; set; } = default!;

    /// <summary>Human readable evidence message.</summary>
    public Input<string> Message { get; set; } = default!;

    /// <summary>Tenant the workflow runs for; empty means the shared base.</summary>
    public Input<string> TenantId { get; set; } = default!;

    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        var collector = context.GetRequiredService<WorkflowEvidenceCollector>();
        var eventName = context.Get(EventName) ?? string.Empty;
        var message = context.Get(Message) ?? string.Empty;
        var tenantId = context.Get(TenantId) ?? string.Empty;

        collector.Record(new WorkflowEvidenceEntry(
            context.WorkflowExecutionContext.Id,
            tenantId,
            eventName,
            message,
            DateTimeOffset.UtcNow));
        context.AddExecutionLogEntry("Info", $"Evidence: {message}");

        // The activity completed its work, so the workflow proceeds to the
        // next step.
        await context.CompleteActivityAsync();
    }
}
