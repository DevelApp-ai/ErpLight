using ERP.Host.Services.Knowledge;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// The status of one knowledge answer request (TDS v3.0 section 9.3,
/// milestone M24 part 4): the tool surface only returns Answered
/// entries; a Failed entry fails closed.
/// </summary>
public enum KnowledgeAnswerStatus
{
    /// <summary>The request is accepted; the run has not produced its outcome yet.</summary>
    Pending = 0,

    /// <summary>The workflow stored a mapped answer view.</summary>
    Answered = 1,

    /// <summary>The workflow failed; the error text is on the entry.</summary>
    Failed = 2
}

/// <summary>
/// One accepted knowledge question (TDS v3.0 section 9.3, milestone
/// M24 part 4): the request id keys the answer in the store; the asked
/// by column carries the caller identity for the evidence pack.
/// </summary>
/// <param name="RequestId">The key of the request and its answer.</param>
/// <param name="Question">The question asked.</param>
/// <param name="AskedBy">The caller identity of the invoking user.</param>
/// <param name="TenantId">The optional tenant scope of the invocation.</param>
/// <param name="AskedAtUtc">The UTC timestamp of the request.</param>
public sealed record KnowledgeAnswerRequest(
    Guid RequestId,
    string Question,
    string AskedBy,
    string? TenantId,
    DateTimeOffset AskedAtUtc);

/// <summary>
/// One stored knowledge answer (TDS v3.0 section 9.3, milestone M24
/// part 4): the answer ledger behind the MCP tool surface. The
/// request exists before the run starts, so even a run that never
/// completes leaves a traceable entry, and the workflow attaches the
/// instance id and the outcome once the run concludes.
/// </summary>
/// <param name="Request">The accepted question.</param>
/// <param name="WorkflowInstanceId">The Elsa instance id of the answer run, once it started.</param>
/// <param name="Answer">The mapped answer view, once the run answered.</param>
/// <param name="Error">The failure text, when the run failed.</param>
/// <param name="Status">The lifecycle status of the request.</param>
public sealed record StoredKnowledgeAnswer(
    KnowledgeAnswerRequest Request,
    string? WorkflowInstanceId,
    KnowledgeAnswerView? Answer,
    string? Error,
    KnowledgeAnswerStatus Status);

/// <summary>
/// In-memory knowledge answer store (TDS v3.0 section 9.3, milestone
/// M24 part 4): the answer ledger behind the knowledge workflow and
/// the MCP tool surface. In memory next to Elsa's in-memory stores,
/// like the approval ticket store and the obligation watch store; a
/// database backed ledger is a rollout item. Thread safe because the
/// tool endpoints and the workflow callbacks run in concurrent scopes.
/// </summary>
public sealed class KnowledgeAnswerStore
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, StoredKnowledgeAnswer> _answers = new();

    /// <summary>Creates and stores one pending request; duplicate ids are refused.</summary>
    public StoredKnowledgeAnswer Add(KnowledgeAnswerRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        lock (_gate)
        {
            if (_answers.ContainsKey(request.RequestId))
            {
                throw new InvalidOperationException(
                    $"knowledge answer request '{request.RequestId}' already exists");
            }

            var entry = new StoredKnowledgeAnswer(request, null, null, null, KnowledgeAnswerStatus.Pending);
            _answers[request.RequestId] = entry;
            return entry;
        }
    }

    /// <summary>Reads one entry; false when the request is unknown.</summary>
    public bool TryGet(Guid requestId, out StoredKnowledgeAnswer answer)
    {
        lock (_gate)
        {
            return _answers.TryGetValue(requestId, out answer!);
        }
    }

    /// <summary>
    /// Attaches the workflow instance id once the answer run started,
    /// so the request, the evidence pack and the execution journal
    /// share one trace id.
    /// </summary>
    public StoredKnowledgeAnswer AttachWorkflow(Guid requestId, string workflowInstanceId)
    {
        ArgumentNullException.ThrowIfNull(workflowInstanceId);

        lock (_gate)
        {
            if (!_answers.TryGetValue(requestId, out var entry))
            {
                throw new KeyNotFoundException($"no knowledge answer request '{requestId}' exists");
            }

            entry = entry with { WorkflowInstanceId = workflowInstanceId };
            _answers[requestId] = entry;
            return entry;
        }
    }

    /// <summary>
    /// Records the mapped answer of a concluded run. Answering twice,
    /// answering a failed request or answering an unknown request is
    /// refused, never silently overwritten: a failed entry can only be
    /// answered by a new request.
    /// </summary>
    public StoredKnowledgeAnswer SetAnswered(Guid requestId, KnowledgeAnswerView answer)
    {
        ArgumentNullException.ThrowIfNull(answer);

        lock (_gate)
        {
            var entry = GetMutable(requestId);
            if (entry.Status == KnowledgeAnswerStatus.Answered)
            {
                throw new InvalidOperationException(
                    $"knowledge answer request '{requestId}' is already answered");
            }

            if (entry.Status == KnowledgeAnswerStatus.Failed)
            {
                throw new InvalidOperationException(
                    $"knowledge answer request '{requestId}' already failed; a late answer cannot overwrite the recorded failure");
            }

            entry = entry with { Answer = answer, Error = null, Status = KnowledgeAnswerStatus.Answered };
            _answers[requestId] = entry;
            return entry;
        }
    }

    /// <summary>
    /// Records the failure of a run; the error text lands on the entry
    /// so the tool surface can fail closed with the cause.
    /// </summary>
    public StoredKnowledgeAnswer SetFailed(Guid requestId, string error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            throw new InvalidOperationException("the knowledge answer failure text must be non-empty");
        }

        lock (_gate)
        {
            var entry = GetMutable(requestId);
            if (entry.Status == KnowledgeAnswerStatus.Answered)
            {
                throw new InvalidOperationException(
                    $"knowledge answer request '{requestId}' is already answered; a late failure cannot overwrite it");
            }

            entry = entry with { Answer = null, Error = error, Status = KnowledgeAnswerStatus.Failed };
            _answers[requestId] = entry;
            return entry;
        }
    }

    /// <summary>Lists every entry, oldest request first.</summary>
    public IReadOnlyList<StoredKnowledgeAnswer> List()
    {
        lock (_gate)
        {
            return _answers.Values
                .OrderBy(entry => entry.Request.AskedAtUtc)
                .ToList();
        }
    }

    private StoredKnowledgeAnswer GetMutable(Guid requestId)
    {
        if (!_answers.TryGetValue(requestId, out var entry))
        {
            throw new KeyNotFoundException($"no knowledge answer request '{requestId}' exists");
        }

        return entry;
    }
}
