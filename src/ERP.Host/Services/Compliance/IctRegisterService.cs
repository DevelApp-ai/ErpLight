using ERP.Host.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The host ICT services register service (TDS v3.0 section 10.3,
/// milestone M18): the DORA register of information. Entries link to
/// the M16 legal contract register (supply-chain security, NIS2
/// Article 21(2)(d)) and carry the security clause tracking payload;
/// every registration lands in the audit store.
/// </summary>
public class IctRegisterService : IIctRegisterService
{
    private static readonly string[] Criticalities = { "critical", "important", "supporting" };

    private readonly ComplianceDbContext _database;
    private readonly ModelingDbContext _modeling;
    private readonly IAuditService _audit;
    private readonly ILogger<IctRegisterService> _logger;

    public IctRegisterService(
        ComplianceDbContext database,
        ModelingDbContext modeling,
        IAuditService audit,
        ILogger<IctRegisterService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _modeling = modeling ?? throw new ArgumentNullException(nameof(modeling));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<IctServiceRow> AddServiceAsync(
        string provider,
        string serviceDescription,
        string criticality,
        Guid? contractRef,
        string? contractClausesJson,
        Guid? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceDescription);
        ArgumentException.ThrowIfNullOrWhiteSpace(criticality);
        var normalized = criticality.Trim().ToLowerInvariant();
        if (!Criticalities.Contains(normalized))
        {
            throw new ArgumentException(
                "The criticality must be one of: " + string.Join(", ", Criticalities) + ".");
        }

        // The DORA register links to the M16 contract register; an
        // unknown contract reference is a broken link, refused loudly.
        if (contractRef is Guid contract)
        {
            var linked = await _modeling.Contracts.FirstOrDefaultAsync(
                candidate => candidate.Id == contract, cancellationToken);
            if (linked is null)
            {
                throw new KeyNotFoundException("The contract '" + contract + "' is unknown.");
            }
        }

        var row = new IctServiceRow
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Provider = provider,
            ServiceDescription = serviceDescription,
            Criticality = normalized,
            ContractRef = contractRef,
            ContractClausesJson = contractClausesJson,
            CreatedAtUtc = DateTime.UtcNow,
        };
        _database.IctServices.Add(row);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "ICT register: added {Provider} service ({Criticality}, contract {ContractRef})",
            provider, normalized, contractRef?.ToString() ?? "-");
        await _audit.RecordAsync(
            "compliance-service", "ict-service-registered", "compliance", "ictService", row.Id, serviceDescription, tenantId, "compliance-log",
            cancellationToken);
        return row;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<IctServiceRow>> ListServicesAsync(
        Guid? tenantId, CancellationToken cancellationToken = default)
    {
        var query = _database.IctServices.AsQueryable();
        if (tenantId is Guid tenant)
        {
            query = query.Where(service => service.TenantId == tenant);
        }

        return await query
            .OrderBy(service => service.Provider)
            .ThenBy(service => service.Id)
            .ToListAsync(cancellationToken);
    }
}
