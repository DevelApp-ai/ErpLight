using ERP.Host.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The legal hold service over compliance.legal_hold (TDS v3.0 section
/// 10.1, milestone M18): one active hold per (tenant, module, entity);
/// released rows stay in place so the audit trail keeps every hold the
/// erasure drills honored.
/// </summary>
public class LegalHoldService : ILegalHoldService
{
    private readonly ComplianceDbContext _database;
    private readonly ILogger<LegalHoldService> _logger;

    public LegalHoldService(ComplianceDbContext database, ILogger<LegalHoldService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<LegalHold> AddAsync(
        string module,
        string entity,
        string reason,
        Guid? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(module) || string.IsNullOrWhiteSpace(entity))
        {
            throw new InvalidOperationException("a legal hold needs both a module and an entity");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new InvalidOperationException("a legal hold needs a reason");
        }

        var active = await _database.LegalHolds.AnyAsync(
            hold => hold.ReleasedAtUtc == null
                && hold.TenantId == tenantId
                && hold.Module == module
                && hold.Entity == entity,
            cancellationToken);
        if (active)
        {
            throw new InvalidOperationException(
                $"a legal hold is already active on {module}/{entity}");
        }

        var row = new LegalHold
        {
            Id = Guid.NewGuid(),
            Module = module,
            Entity = entity,
            Reason = reason,
            TenantId = tenantId,
            PlacedAtUtc = DateTime.UtcNow,
        };
        _database.LegalHolds.Add(row);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Compliance: legal hold placed on {Module}/{Entity} (tenant {TenantId})",
            module, entity, tenantId);
        return row;
    }

    /// <inheritdoc />
    public async Task ReleaseAsync(Guid holdId, CancellationToken cancellationToken = default)
    {
        var row = await _database.LegalHolds.FirstOrDefaultAsync(
            hold => hold.Id == holdId,
            cancellationToken)
            ?? throw new KeyNotFoundException($"no legal hold '{holdId}' exists");

        if (row.ReleasedAtUtc is not null)
        {
            throw new InvalidOperationException($"the legal hold '{holdId}' is already released");
        }

        row.ReleasedAtUtc = DateTime.UtcNow;
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Compliance: legal hold {HoldId} released", holdId);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<LegalHold>> ListActiveAsync(
        Guid? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        var rows = await _database.LegalHolds.AsNoTracking()
            .Where(hold => hold.ReleasedAtUtc == null && hold.TenantId == tenantId)
            .OrderBy(hold => hold.PlacedAtUtc)
            .ToListAsync(cancellationToken);
        return rows;
    }
}
