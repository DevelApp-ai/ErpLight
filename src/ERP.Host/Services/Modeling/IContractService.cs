using ERP.Host.Data;
using ERP.ModelingPrimitives;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// The host contract service (TDS v3.0 section 6.9, milestone M16):
/// persists the contract and obligation registers, delegates the rules
/// to the ERP.ModelingPrimitives contracts engine (expiry guards, the
/// renewal notice window, due obligations), and serves the data the M17
/// obligation-monitoring workflows will consume.
/// </summary>
public interface IContractService
{
    /// <summary>
    /// Adds a contract after its validity period passes the period check.
    /// </summary>
    /// <param name="contract">The contract.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The persisted contract row.</returns>
    /// <exception cref="InvalidOperationException">When the period ends before it starts.</exception>
    Task<LegalContract> AddContractAsync(
        Contract contract, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds an obligation register entry for a contract.
    /// </summary>
    /// <param name="contractRef">The contract the obligation belongs to.</param>
    /// <param name="obligation">The obligation entry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The persisted obligation row.</returns>
    /// <exception cref="KeyNotFoundException">When the contract does not exist.</exception>
    Task<LegalObligation> AddObligationAsync(
        Guid contractRef, Obligation obligation, CancellationToken cancellationToken = default);

    /// <summary>
    /// The open obligations due on or before the given day.
    /// </summary>
    /// <param name="today">The day to evaluate against.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The due obligations.</returns>
    Task<IReadOnlyList<Obligation>> FindDueObligationsAsync(
        DateOnly today, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads one obligation register entry by id.
    /// </summary>
    /// <param name="obligationId">The obligation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The obligation row.</returns>
    /// <exception cref="KeyNotFoundException">When the obligation does not exist.</exception>
    Task<LegalObligation> GetObligationAsync(
        Guid obligationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records the human fulfillment confirmation: closes an open
    /// obligation register entry so it leaves the due-obligation query.
    /// </summary>
    /// <param name="obligationId">The obligation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The closed obligation row.</returns>
    /// <exception cref="KeyNotFoundException">When the obligation does not exist.</exception>
    /// <exception cref="InvalidOperationException">When the obligation is not open.</exception>
    Task<LegalObligation> FulfillObligationAsync(
        Guid obligationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The write-path rule for contract-governed operations: refuses
    /// operations on expired contracts.
    /// </summary>
    /// <param name="contractId">The contract.</param>
    /// <param name="today">The day to evaluate against.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The decision with the expiry date when refused.</returns>
    /// <exception cref="KeyNotFoundException">When the contract does not exist.</exception>
    Task<ContractDecision> ValidateActiveOperationAsync(
        Guid contractId, DateOnly today, CancellationToken cancellationToken = default);

    /// <summary>
    /// The renewal decision: allowed only inside the notice window for a
    /// non-expired, auto-renewing contract.
    /// </summary>
    /// <param name="contractId">The contract.</param>
    /// <param name="today">The day to evaluate against.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The decision with the reason, e.g. when the notice window opens.</returns>
    /// <exception cref="KeyNotFoundException">When the contract does not exist.</exception>
    Task<ContractDecision> EvaluateRenewalAsync(
        Guid contractId, DateOnly today, CancellationToken cancellationToken = default);
}
