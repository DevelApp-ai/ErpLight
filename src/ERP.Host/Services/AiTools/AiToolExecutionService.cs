using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Common.Models;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Messages;
using ERP.SchemaRegistry;
using ERP.Host.Services.Knowledge;
using ERP.Host.Services.Workflows;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.AiTools;

/// <summary>
/// The AI tool execution service (TDS v3.0 sections 9.1 to 9.3,
/// milestone M24 part 4): one pipeline for every tool invoke:
/// permission (the module's plugin policy), server-side input
/// re-validation (M15 SchemaValidator, draft 2020-12), the HITL risk
/// tier gate, dispatch through the tool's named Elsa workflow, and a
/// structural re-validation of the outcome before anything returns to
/// the caller. Fail-closed everywhere: an unknown tool, a policy
/// failure, an invalid input, a tier above 1 without a registered
/// human-approval workflow, a lost run or a contract-violating answer
/// is an exception, never a degraded answer.
/// </summary>
public sealed class AiToolExecutionService
{
    private readonly AiToolRegistry _registry;
    private readonly AiToolPermissionService _permissions;
    private readonly IWorkflowRuntime _workflowRuntime;
    private readonly KnowledgeAnswerStore _answers;
    private readonly ILogger<AiToolExecutionService> _logger;

    public AiToolExecutionService(
        AiToolRegistry registry,
        AiToolPermissionService permissions,
        IWorkflowRuntime workflowRuntime,
        KnowledgeAnswerStore answers,
        ILogger<AiToolExecutionService> logger)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _workflowRuntime = workflowRuntime ?? throw new ArgumentNullException(nameof(workflowRuntime));
        _answers = answers ?? throw new ArgumentNullException(nameof(answers));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Invokes one tool for one caller.
    /// </summary>
    /// <param name="user">The invoking user; the permission gate reads their plugin policies.</param>
    /// <param name="toolName">The exact tool name.</param>
    /// <param name="input">The parsed request body.</param>
    /// <param name="tenantId">The optional tenant scope of the invocation (X-Tenant-Id).</param>
    /// <exception cref="KeyNotFoundException">The tool is not registered.</exception>
    /// <exception cref="UnauthorizedAccessException">The caller does not hold the tool's plugin policy.</exception>
    /// <exception cref="ArgumentException">The input does not satisfy the tool's draft 2020-12 schema.</exception>
    /// <exception cref="InvalidOperationException">The tier gate or the outcome re-validation failed closed.</exception>
    public async Task<StoredKnowledgeAnswer> InvokeAsync(
        ClaimsPrincipal user,
        string toolName,
        JsonNode input,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        ArgumentNullException.ThrowIfNull(input);

        var tool = _registry.Find(toolName)
            ?? throw new KeyNotFoundException($"no AI tool '{toolName}' is registered.");

        // Gate 1, permissions: tools the caller cannot invoke do not
        // exist for them.
        await _permissions.EnsureAuthorizedAsync(user, tool, cancellationToken);

        // Gate 2, server-side input re-validation (M15): the tool
        // contract is enforced by the host, never trusted from the
        // caller. No generic write tools exist: the schema is strict
        // (additionalProperties false).
        if (input is not JsonObject document)
        {
            throw new ArgumentException($"the AI tool '{tool.ToolName}' expects a JSON object input.");
        }

        var outcome = SchemaValidator.Compile(tool.InputSchema).Validate(document);
        if (!outcome.IsValid)
        {
            var violations = string.Join(
                "; ",
                outcome.Issues.Select(issue => $"{issue.InstancePath}: {issue.Message}"));
            throw new ArgumentException(
                $"the AI tool '{tool.ToolName}' rejected the input: {violations}");
        }

        // Gate 3, the HITL risk tier (TDS 9.2): tier 1 (read-only
        // decision support) executes; tiers 2 and 3 stay fail-closed
        // until a human-approval workflow is registered for the tool.
        // Nothing money-adjacent or regulatory runs without a human.
        if (tool.RiskTier > AiToolRiskTier.Tier1)
        {
            throw new InvalidOperationException(
                $"the AI tool '{tool.ToolName}' is risk tier {(int)tool.RiskTier}; nothing above tier 1 executes without a registered human-approval workflow.");
        }

        // Only the knowledge answer workflow is dispatchable in part
        // 4; a registry entry naming any other workflow fails closed
        // rather than guessing a dispatch.
        if (!string.Equals(tool.WorkflowDefinitionId, KnowledgeWorkflowBuilder.DefinitionId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"the AI tool '{tool.ToolName}' has no executable workflow; the invoke fails closed.");
        }

        // The request exists before the run starts, so even a run that
        // never reaches its activity leaves a traceable entry.
        var requestId = Guid.NewGuid();
        var question = document["question"]!.GetValue<string>();
        var maxChunks = document["maxChunks"] is { } chunkNode && chunkNode.GetValueKind() == JsonValueKind.Number
            ? chunkNode.GetValue<int>()
            : 5;

        // The M15 validator carries no numeric bound keywords yet, so
        // the chunk budget of the strict contract (1 to the maximum
        // 10) is bounded by the host itself, before anything runs.
        if (maxChunks is < 1 or > 10)
        {
            throw new ArgumentException(
                $"the AI tool '{tool.ToolName}' rejected the input: /maxChunks: the value must be at least 1 and at most the maximum 10.");
        }

        _answers.Add(new KnowledgeAnswerRequest(
            requestId,
            question,
            user.Identity?.Name ?? "unknown",
            tenantId,
            DateTimeOffset.UtcNow));

        string workflowInstanceId;
        try
        {
            var client = await _workflowRuntime.CreateClientAsync();
            var result = await client.CreateAndRunInstanceAsync(new CreateAndRunWorkflowInstanceRequest
            {
                WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(
                    tool.WorkflowDefinitionId,
                    VersionOptions.Latest),
                Input = new Dictionary<string, object>
                {
                    ["question"] = question,
                    ["requestId"] = requestId.ToString(),
                    ["maxChunks"] = maxChunks,
                    ["tenantId"] = tenantId ?? string.Empty
                },
                CorrelationId = $"knowledge-question:{requestId}"
            });
            workflowInstanceId = result.WorkflowInstanceId;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The run surfaced its failure to the caller: the ledger
            // carries the failed request when the activity reached
            // its catch, and the failure is loud either way.
            if (_answers.TryGet(requestId, out var failed) && failed.Status == KnowledgeAnswerStatus.Failed)
            {
                throw new InvalidOperationException(
                    $"the AI tool '{tool.ToolName}' failed for request {requestId}: {failed.Error}");
            }

            _answers.SetFailed(requestId, ex.Message);
            throw new InvalidOperationException(
                $"the AI tool '{tool.ToolName}' failed for request {requestId}: {ex.Message}", ex);
        }

        // The run id ties the request, the evidence pack and the
        // execution journal into one trace.
        var stored = _answers.AttachWorkflow(requestId, workflowInstanceId);

        // The outcome must be a stored, answered entry; a pending or
        // failed entry fails closed.
        if (_answers.TryGet(requestId, out var concluded))
        {
            stored = concluded;
        }

        if (stored.Status != KnowledgeAnswerStatus.Answered || stored.Answer is null)
        {
            throw new InvalidOperationException(
                $"the AI tool '{tool.ToolName}' produced no stored answer for request {requestId}"
                + (stored.Error is null ? "." : $": {stored.Error}"));
        }

        // Gate 4, structural outcome re-validation (TDS 9.3.4): a
        // grounded answer must carry at least one citation, an
        // ungrounded answer none; nothing can masquerade as sourced.
        if (stored.Answer.Grounded && stored.Answer.Citations.Count == 0)
        {
            throw new InvalidOperationException(
                $"the AI tool '{tool.ToolName}' produced a grounded answer without citations for request {requestId}; the outcome fails closed.");
        }

        if (!stored.Answer.Grounded && stored.Answer.Citations.Count > 0)
        {
            throw new InvalidOperationException(
                $"the AI tool '{tool.ToolName}' produced an ungrounded answer with citations for request {requestId}; the outcome fails closed.");
        }

        _logger.LogInformation(
            "AI tools: '{ToolName}' answered request {RequestId} for {AskedBy} (grounded: {Grounded}, citations: {Citations}, workflow instance {InstanceId}).",
            tool.ToolName, requestId, stored.Request.AskedBy, stored.Answer.Grounded, stored.Answer.Citations.Count, stored.WorkflowInstanceId);
        return stored;
    }

    /// <summary>
    /// Serializes one stored answer for the tool result payload.
    /// </summary>
    public static string SerializeResult(StoredKnowledgeAnswer stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        return JsonSerializer.Serialize(new
        {
            requestId = stored.Request.RequestId,
            question = stored.Request.Question,
            askedBy = stored.Request.AskedBy,
            workflowInstanceId = stored.WorkflowInstanceId,
            status = stored.Status.ToString().ToLowerInvariant(),
            answer = stored.Answer is null
                ? null
                : new
                {
                    text = stored.Answer.Answer,
                    grounded = stored.Answer.Grounded,
                    topSimilarity = stored.Answer.TopSimilarity,
                    citations = stored.Answer.Citations.Select(citation => new
                    {
                        index = citation.Index,
                        sourceKey = citation.SourceKey,
                        citation = citation.Citation
                    }),
                    supportingChunks = stored.Answer.SupportingChunks.Select(chunk => new
                    {
                        chunkId = chunk.ChunkId,
                        sourceKey = chunk.SourceKey,
                        sourceTitle = chunk.SourceTitle,
                        citation = chunk.Citation,
                        content = chunk.Content,
                        similarity = chunk.Similarity,
                        graphJoined = chunk.GraphJoined
                    })
                }
        });
    }
}
