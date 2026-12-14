using ERP.Host.Data;
using ERP.ModelingPrimitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// The host contract service (TDS v3.0 section 6.9, milestone M16): the
/// storage-backed contract and obligation registers. Every rule check
/// delegates to the contracts engine: the expiry guard blocks operations
/// on expired contracts, the renewal decision is allowed only inside the
/// notice window, and the due-obligation query serves the open register
/// entries the M17 monitoring workflows act on.
/// </summary>
public class ContractService : IContractService
{
    private readonly ModelingDbContext _database;
    private readonly ILogger<ContractService> _logger;

    public ContractService(ModelingDbContext database, ILogger<ContractService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<LegalContract> AddContractAsync(
        Contract contract, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contract);
        if (contract.ValidTo is { } validTo && validTo < contract.ValidFrom)
        {
            throw new InvalidOperationException("the contract validity period ends before it starts");
        }

        var row = new LegalContract
        {
            Id = contract.Id == Guid.Empty ? Guid.NewGuid() : contract.Id,
            RelationshipRef = contract.RelationshipRef,
            TermSchemaRef = contract.TermSchemaRef,
            ValidFrom = contract.ValidFrom,
            ValidTo = contract.ValidTo,
            AutoRenew = contract.AutoRenew,
            RenewalNoticeDays = contract.RenewalNoticeDays,
            CreatedAtUtc = DateTime.UtcNow,
        };
        _database.Contracts.Add(row);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Contracts: added contract {ContractId}", row.Id);
        return row;
    }

    /// <inheritdoc />
    public async Task<LegalObligation> AddObligationAsync(
        Guid contractRef, Obligation obligation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(obligation);

        _ = await _database.Contracts.FirstOrDefaultAsync(c => c.Id == contractRef, cancellationToken)
            ?? throw new KeyNotFoundException($"contract '{contractRef}' does not exist");

        var row = new LegalObligation
        {
            Id = Guid.NewGuid(),
            ContractRef = contractRef,
            ObligationType = obligation.ObligationType,
            DueOn = obligation.DueOn,
            DueRule = obligation.DueRule,
            Status = obligation.Status,
            CreatedAtUtc = DateTime.UtcNow,
        };
        _database.Obligations.Add(row);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Contracts: added '{ObligationType}' obligation {ObligationId} to contract {ContractId}",
            obligation.ObligationType, row.Id, contractRef);
        return row;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Obligation>> FindDueObligationsAsync(
        DateOnly today, CancellationToken cancellationToken = default)
    {
        var open = await _database.Obligations
            .Where(o => o.Status == "open")
            .OrderBy(o => o.DueOn)
            .ToListAsync(cancellationToken);
        return Contracts.FindDueObligations(open.Select(ToObligation), today).ToList();
    }

    /// <inheritdoc />
    public async Task<LegalObligation> GetObligationAsync(
        Guid obligationId, CancellationToken cancellationToken = default)
        => await _database.Obligations.FirstOrDefaultAsync(o => o.Id == obligationId, cancellationToken)
            ?? throw new KeyNotFoundException($"obligation '{obligationId}' does not exist");

    /// <inheritdoc />
    public async Task<LegalObligation> FulfillObligationAsync(
        Guid obligationId, CancellationToken cancellationToken = default)
    {
        var row = await _database.Obligations.FirstOrDefaultAsync(o => o.Id == obligationId, cancellationToken)
            ?? throw new KeyNotFoundException($"obligation '{obligationId}' does not exist");
        if (!string.Equals(row.Status, "open", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"obligation '{obligationId}' is not open");
        }

        row.Status = "fulfilled";
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Contracts: fulfilled obligation {ObligationId}", row.Id);
        return row;
    }

    /// <inheritdoc />
    public async Task<ContractDecision> ValidateActiveOperationAsync(
        Guid contractId, DateOnly today, CancellationToken cancellationToken = default)
        => Contracts.ValidateActiveOperation(await ContractAsync(contractId, cancellationToken), today);

    /// <inheritdoc />
    public async Task<ContractDecision> EvaluateRenewalAsync(
        Guid contractId, DateOnly today, CancellationToken cancellationToken = default)
        => Contracts.EvaluateRenewal(await ContractAsync(contractId, cancellationToken), today);

    private async Task<Contract> ContractAsync(Guid contractId, CancellationToken cancellationToken)
        => ToContract(await _database.Contracts.FirstOrDefaultAsync(c => c.Id == contractId, cancellationToken)
            ?? throw new KeyNotFoundException($"contract '{contractId}' does not exist"));

    private static Contract ToContract(LegalContract row)
        => new(row.Id, row.RelationshipRef, row.TermSchemaRef, row.ValidFrom, row.ValidTo, row.AutoRenew, row.RenewalNoticeDays);

    private static Obligation ToObligation(LegalObligation row)
        => new(row.ContractRef, row.ObligationType, row.DueOn, row.DueRule, row.Status);
}
