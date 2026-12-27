using Elsa.Extensions;
using Elsa.Workflows;
using Elsa.Workflows.Attributes;
using ERP.Host.Services.Knowledge;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// The knowledge answer activity (TDS v3.0 sections 6.9 and 9.3,
/// milestone M24 part 4): answers one question through the host
/// IKnowledgeAnswerFlow seam and stores the mapped answer on the
/// request keyed by the run input. The answer service and the
/// synthesis providers stay behind the seam; the activity records the
/// outcome in the answer store and the evidence pack, and failures are
/// loud: a failed answer marks the store entry and rethrows, so
/// nothing can masquerade as a sourced answer.
/// </summary>
[Activity("ErpLight", "Answers one knowledge question with citations and stores the answer")]
public sealed class AnswerKnowledgeQuestionActivity : Activity
{
    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        // The inputs travel with the instance the flow started the run
        // with; a run without a question is a wiring fault, not an
        // answerable request.
        var question = context.TryGetWorkflowInput<string>("question", out var questionInput)
            ? questionInput
            : throw new InvalidOperationException("the knowledge answer workflow started without a question.");
        var requestIdText = context.TryGetWorkflowInput<string>("requestId", out var requestIdInput)
            ? requestIdInput
            : string.Empty;
        if (!Guid.TryParse(requestIdText, out var requestId))
        {
            throw new InvalidOperationException(
                $"the knowledge answer workflow started without a valid request id ('{requestIdText}').");
        }

        var maxChunks = context.TryGetWorkflowInput<int>("maxChunks", out var maxChunksInput)
            ? maxChunksInput
            : 5;
        var tenantId = context.TryGetWorkflowInput<string>("tenantId", out var tenantIdInput)
            ? tenantIdInput
            : string.Empty;

        var flow = context.GetRequiredService<IKnowledgeAnswerFlow>();
        var store = context.GetRequiredService<KnowledgeAnswerStore>();
        var collector = context.GetRequiredService<WorkflowEvidenceCollector>();

        try
        {
            var answer = await flow.AnswerAsync(question, maxChunks, context.CancellationToken);

            // The store is the answer ledger: the tool surface reads
            // the outcome from here, never from the workflow return
            // value.
            store.SetAnswered(requestId, answer);
            collector.Record(new WorkflowEvidenceEntry(
                context.WorkflowExecutionContext.Id,
                tenantId,
                "knowledge-answered",
                $"knowledge question answered (grounded: {answer.Grounded}, citations: {answer.Citations.Count})",
                DateTimeOffset.UtcNow));
            context.AddExecutionLogEntry(
                "Info",
                $"Knowledge question answered (grounded: {answer.Grounded}, citations: {answer.Citations.Count}).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fail loud and fail closed: the store entry carries the
            // failure, the evidence pack records it, and the rethrow
            // faults the run; the tool surface never sees an answer.
            store.SetFailed(requestId, ex.Message);
            collector.Record(new WorkflowEvidenceEntry(
                context.WorkflowExecutionContext.Id,
                tenantId,
                "knowledge-answer-failed",
                $"knowledge question failed: {ex.Message}",
                DateTimeOffset.UtcNow));
            throw;
        }

        await context.CompleteActivityAsync();
    }
}
