using Elsa.Common.Models;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Runtime.Options;
using ERP.Host.Services.Modeling;
using ERP.SharedKernel.Legal;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// The Elsa-backed IObligationFlow implementation (TDS v3.0 section
/// 6.7, milestone M17): starting a watch validates the obligation
/// against the M16 register (open and due), creates the watching entry
/// and starts the monitoring workflow carrying the human task;
/// confirming the fulfillment closes the register entry first, then
/// updates the watch and resumes the blocked run through the typed
/// bookmark stimulus, so the register, the watch, the evidence pack and
/// the execution journal share one trace. The seam in SharedKernel
/// stays engine-free; this implementation is only registered while
/// Workflows:Enabled is on.
/// </summary>
public sealed class ElsaObligationFlow : IObligationFlow
{
    private readonly ObligationWatchStore _store;
    private readonly WorkflowEvidenceCollector _evidence;
    private readonly IContractService _contracts;
    private readonly IWorkflowRuntime _workflowRuntime;
    private readonly IWorkflowResumer _workflowResumer;
    private readonly ILogger<ElsaObligationFlow> _logger;

    public ElsaObligationFlow(
        ObligationWatchStore store,
        WorkflowEvidenceCollector evidence,
        IContractService contracts,
        IWorkflowRuntime workflowRuntime,
        IWorkflowResumer workflowResumer,
        ILogger<ElsaObligationFlow> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _evidence = evidence ?? throw new ArgumentNullException(nameof(evidence));
        _contracts = contracts ?? throw new ArgumentNullException(nameof(contracts));
        _workflowRuntime = workflowRuntime ?? throw new ArgumentNullException(nameof(workflowRuntime));
        _workflowResumer = workflowResumer ?? throw new ArgumentNullException(nameof(workflowResumer));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<ObligationWatch> StartWatchAsync(
        ObligationWatchRequest request,
        DateOnly today,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The register is the ledger of record: only open obligations
        // that are due enter monitoring, so the watch surface and the
        // due-obligation query never disagree.
        var obligation = await _contracts.GetObligationAsync(request.ObligationId, cancellationToken);
        if (!string.Equals(obligation.Status, "open", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"obligation '{request.ObligationId}' is not open");
        }

        if (obligation.DueOn is not { } dueOn)
        {
            throw new InvalidOperationException(
                $"obligation '{request.ObligationId}' has no due date yet; compute it before watching");
        }

        if (dueOn > today)
        {
            throw new InvalidOperationException(
                $"obligation '{request.ObligationId}' is not due until {dueOn:yyyy-MM-dd}");
        }

        // The watch exists before the run starts, so even a run that
        // never reaches its bookmark leaves a watching, fulfillable entry.
        var watch = _store.Add(request, obligation);

        var client = await _workflowRuntime.CreateClientAsync();
        var result = await client.CreateAndRunInstanceAsync(new CreateAndRunWorkflowInstanceRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(
                ObligationWorkflowBuilder.DefinitionId,
                VersionOptions.Latest),
            Input = new Dictionary<string, object>
            {
                ["obligationId"] = watch.ObligationId.ToString(),
                ["obligationType"] = watch.ObligationType,
                ["contractRef"] = watch.ContractRef.ToString(),
                ["tenantId"] = watch.TenantId?.ToString() ?? string.Empty,
                ["requestedBy"] = watch.RequestedBy
            },
            CorrelationId = $"obligation-watch:{watch.ObligationId}"
        });

        // The run id ties the watch to the evidence pack entry and the
        // execution journal, so the human task is traceable end to end.
        watch = _store.AttachWorkflow(watch.ObligationId, result.WorkflowInstanceId);
        _evidence.Record(new WorkflowEvidenceEntry(
            result.WorkflowInstanceId,
            watch.TenantId?.ToString() ?? string.Empty,
            "obligation-watch-started",
            $"watch started: {watch.ObligationType} obligation {watch.ObligationId}",
            DateTimeOffset.UtcNow));

        _logger.LogInformation(
            "Obligations: watch {ObligationId} ({ObligationType}) requested by {RequestedBy}, workflow instance {InstanceId}.",
            watch.ObligationId, watch.ObligationType, watch.RequestedBy, result.WorkflowInstanceId);
        return watch;
    }

    /// <inheritdoc />
    public async Task<ObligationWatch> FulfillAsync(
        Guid obligationId,
        string fulfilledBy,
        CancellationToken cancellationToken = default)
    {
        // The confirmer is validated before anything mutates, so a blank
        // confirmation leaves the register and the watch untouched.
        if (string.IsNullOrWhiteSpace(fulfilledBy))
        {
            throw new InvalidOperationException("the obligation confirmer must be non-empty");
        }

        // The watch must exist before anything mutates: the register
        // stays the ledger of record, but the monitoring path only
        // closes entries it actually watches.
        if (!_store.TryGet(obligationId, out _))
        {
            throw new KeyNotFoundException($"no obligation watch '{obligationId}' exists");
        }

        // The register closes first, so even a run that never resumes
        // leaves a consistent register: the obligation leaves the
        // due-obligation query the moment a human confirms it.
        await _contracts.FulfillObligationAsync(obligationId, cancellationToken);
        var watch = _store.SetFulfilled(obligationId, fulfilledBy);

        // The confirmation carries the obligation id in the resume input
        // because on resume the resume input replaces the start input in
        // the resumed context.
        var resumed = await _workflowResumer.ResumeAsync<WaitObligationFulfillmentActivity>(
            StimulusPayload(obligationId.ToString()),
            new ResumeBookmarkOptions
            {
                Input = new Dictionary<string, object>
                {
                    ["obligationId"] = obligationId.ToString(),
                    ["fulfilledBy"] = fulfilledBy
                }
            },
            cancellationToken);
        if (!resumed.Any())
        {
            // The confirmation stands even when no run is blocked on the
            // bookmark (e.g. the run never started); the watch is the
            // ledger, the workflow is the orchestration.
            _logger.LogWarning(
                "Obligations: watch {ObligationId} fulfilled by {FulfilledBy} but no workflow instance was waiting on it.",
                obligationId, fulfilledBy);
        }

        _logger.LogInformation(
            "Obligations: watch {ObligationId} fulfilled by {FulfilledBy}.",
            obligationId, fulfilledBy);
        return watch;
    }

    /// <inheritdoc />
    public Task<ObligationWatch> GetAsync(
        Guid obligationId,
        CancellationToken cancellationToken = default)
    {
        if (!_store.TryGet(obligationId, out var watch))
        {
            throw new KeyNotFoundException($"no obligation watch '{obligationId}' exists");
        }

        return Task.FromResult(watch);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ObligationWatch>> ListWatchingAsync(
        Guid? tenantId = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult(_store.ListWatching(tenantId));

    /// <summary>
    /// Builds the bookmark stimulus payload for one obligation. Shared
    /// with the blocking activity so bookmark creation and resume
    /// compute the same stimulus hash.
    /// </summary>
    public static IDictionary<string, object> StimulusPayload(string obligationId)
    {
        return new Dictionary<string, object>
        {
            ["ObligationId"] = obligationId
        };
    }
}
