namespace ERP.SharedKernel.Legal;

/// <summary>
/// The lifecycle state of an obligation watch (TDS v3.0 section 6.7,
/// milestone M17): a watch starts when a due obligation enters monitoring
/// and ends when a human confirms the fulfillment, exactly once.
/// </summary>
public enum ObligationWatchStatus
{
    /// <summary>Waiting for the human fulfillment confirmation.</summary>
    Watching,

    /// <summary>The human confirmed the fulfillment.</summary>
    Fulfilled
}

/// <summary>
/// One obligation watch request (TDS v3.0 section 6.7, milestone M17):
/// the due obligation register entry to monitor, the tenant it belongs
/// to, who asked, and an optional summary for the confirmer.
/// </summary>
/// <param name="ObligationId">The obligation register entry to monitor.</param>
/// <param name="TenantId">The tenant the watch belongs to; null means the shared base.</param>
/// <param name="RequestedBy">Who or what requested the watch, e.g. a user or service name.</param>
/// <param name="Summary">An optional human readable summary for the confirmer.</param>
public sealed record ObligationWatchRequest(
    Guid ObligationId,
    Guid? TenantId = null,
    string RequestedBy = "",
    string? Summary = null);

/// <summary>
/// An obligation watch (TDS v3.0 section 6.7, milestone M17): the
/// monitored obligation register entry plus its lifecycle state. The
/// workflow instance id ties the watch to the engine run that carries
/// the human task, so the evidence pack and the execution journal can be
/// read next to the watch.
/// </summary>
/// <param name="ObligationId">The obligation register entry.</param>
/// <param name="ContractRef">The contract the obligation belongs to.</param>
/// <param name="ObligationType">The obligation type code.</param>
/// <param name="DueOn">The due day; null when a named rule computes it.</param>
/// <param name="TenantId">The tenant the watch belongs to; null means the shared base.</param>
/// <param name="RequestedBy">Who or what requested the watch.</param>
/// <param name="Summary">The optional summary for the confirmer.</param>
/// <param name="Status">The lifecycle status.</param>
/// <param name="FulfilledBy">Who confirmed the fulfillment; null while watching.</param>
/// <param name="FulfilledAtUtc">When the confirmation landed; null while watching.</param>
/// <param name="WorkflowInstanceId">The engine run carrying the human task; null before the run starts.</param>
public sealed record ObligationWatch(
    Guid ObligationId,
    Guid ContractRef,
    string ObligationType,
    DateOnly? DueOn,
    Guid? TenantId,
    string RequestedBy,
    string? Summary,
    ObligationWatchStatus Status,
    string? FulfilledBy = null,
    DateTimeOffset? FulfilledAtUtc = null,
    string? WorkflowInstanceId = null);

/// <summary>
/// The obligation monitoring seam (TDS v3.0 section 6.7, milestone M17):
/// SharedKernel code and plugins start obligation watches, confirm
/// fulfillments and read watches through this interface, free of any
/// workflow engine dependency. The M17 host implements it over Elsa
/// behind the Workflows:Enabled convention, with the M16 obligation
/// register as the ledger of record: watching starts only for open
/// obligations that are due, and confirming a fulfillment closes the
/// register entry, so the due-obligation query and the watch surface
/// never disagree.
/// </summary>
public interface IObligationFlow
{
    /// <summary>
    /// Starts monitoring one due obligation: creates a watching entry and
    /// starts the monitoring workflow carrying the human task.
    /// </summary>
    /// <param name="request">The watch request.</param>
    /// <param name="today">The day to evaluate the due rule against.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The watching entry, with the workflow instance id once the run started.</returns>
    /// <exception cref="KeyNotFoundException">When no obligation exists for the id.</exception>
    /// <exception cref="InvalidOperationException">When the obligation is not open, not due yet, or already being watched.</exception>
    Task<ObligationWatch> StartWatchAsync(
        ObligationWatchRequest request,
        DateOnly today,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Records the human fulfillment confirmation on a watching entry,
    /// closes the obligation register entry and completes the flow that
    /// carries the human task. A watch is fulfilled exactly once.
    /// </summary>
    /// <param name="obligationId">The watched obligation.</param>
    /// <param name="fulfilledBy">Who confirmed the fulfillment.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The fulfilled watch.</returns>
    /// <exception cref="KeyNotFoundException">When no watch exists for the obligation.</exception>
    /// <exception cref="InvalidOperationException">When the watch is already fulfilled, the obligation is no longer open, or the confirmer is blank.</exception>
    Task<ObligationWatch> FulfillAsync(
        Guid obligationId,
        string fulfilledBy,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads one watch by obligation id.
    /// </summary>
    /// <param name="obligationId">The watched obligation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The watch.</returns>
    /// <exception cref="KeyNotFoundException">When no watch exists for the obligation.</exception>
    Task<ObligationWatch> GetAsync(
        Guid obligationId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the watching entries, optionally scoped to one tenant.
    /// </summary>
    /// <param name="tenantId">The tenant scope; null lists watches of every tenant.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The watches still waiting for the fulfillment confirmation.</returns>
    Task<IReadOnlyList<ObligationWatch>> ListWatchingAsync(
        Guid? tenantId = null,
        CancellationToken cancellationToken = default);
}
