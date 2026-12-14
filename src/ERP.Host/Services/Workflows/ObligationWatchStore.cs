using ERP.Host.Data;
using ERP.SharedKernel.Legal;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// In-memory obligation watch store (TDS v3.0 section 6.7, milestone
/// M17): the watch ledger behind the Elsa-backed IObligationFlow. The
/// M16 legal.obligation register stays the ledger of record for the
/// obligation state itself; this store carries the monitoring lifecycle
/// next to it. In memory next to Elsa's in-memory stores, like the
/// approval ticket store; a database backed ledger is a rollout item
/// (docs/M17-Elsa-Spike-Report.md). Thread safe because the obligation
/// endpoints and the workflow callbacks run in concurrent scopes.
/// </summary>
public sealed class ObligationWatchStore
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, ObligationWatch> _watches = new();

    /// <summary>Creates and stores one watching entry for the request.</summary>
    public ObligationWatch Add(ObligationWatchRequest request, LegalObligation obligation)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(obligation);

        lock (_gate)
        {
            if (_watches.TryGetValue(request.ObligationId, out var existing))
            {
                throw new InvalidOperationException(
                    $"obligation '{request.ObligationId}' is already being watched");
            }

            var watch = new ObligationWatch(
                request.ObligationId,
                obligation.ContractRef,
                obligation.ObligationType,
                obligation.DueOn,
                request.TenantId,
                request.RequestedBy,
                request.Summary,
                ObligationWatchStatus.Watching);
            _watches[watch.ObligationId] = watch;
            return watch;
        }
    }

    /// <summary>Reads one watch; false when the obligation is not watched.</summary>
    public bool TryGet(Guid obligationId, out ObligationWatch watch)
    {
        lock (_gate)
        {
            return _watches.TryGetValue(obligationId, out watch!);
        }
    }

    /// <summary>
    /// Attaches the workflow instance id once the monitoring run
    /// started, so the watch, the evidence pack and the execution
    /// journal share one trace id.
    /// </summary>
    public ObligationWatch AttachWorkflow(Guid obligationId, string workflowInstanceId)
    {
        ArgumentNullException.ThrowIfNull(workflowInstanceId);

        lock (_gate)
        {
            if (!_watches.TryGetValue(obligationId, out var watch))
            {
                throw new KeyNotFoundException($"no obligation watch '{obligationId}' exists");
            }

            watch = watch with { WorkflowInstanceId = workflowInstanceId };
            _watches[obligationId] = watch;
            return watch;
        }
    }

    /// <summary>
    /// Records the human fulfillment confirmation on a watching entry.
    /// Confirming twice or confirming an unknown watch is refused, never
    /// silently overwritten.
    /// </summary>
    public ObligationWatch SetFulfilled(Guid obligationId, string fulfilledBy)
    {
        if (string.IsNullOrWhiteSpace(fulfilledBy))
        {
            throw new InvalidOperationException("the obligation confirmer must be non-empty");
        }

        lock (_gate)
        {
            if (!_watches.TryGetValue(obligationId, out var watch))
            {
                throw new KeyNotFoundException($"no obligation watch '{obligationId}' exists");
            }

            if (watch.Status != ObligationWatchStatus.Watching)
            {
                throw new InvalidOperationException($"obligation watch '{obligationId}' is already fulfilled");
            }

            watch = watch with
            {
                Status = ObligationWatchStatus.Fulfilled,
                FulfilledBy = fulfilledBy,
                FulfilledAtUtc = DateTimeOffset.UtcNow
            };
            _watches[obligationId] = watch;
            return watch;
        }
    }

    /// <summary>
    /// Lists the watching entries; when a tenant is given, only that
    /// tenant's watching entries.
    /// </summary>
    public IReadOnlyList<ObligationWatch> ListWatching(Guid? tenantId)
    {
        lock (_gate)
        {
            var watching = _watches.Values
                .Where(watch => watch.Status == ObligationWatchStatus.Watching);
            if (tenantId is not null)
            {
                watching = watching.Where(watch => watch.TenantId == tenantId);
            }

            return watching.OrderBy(watch => watch.ObligationId).ToList();
        }
    }
}
