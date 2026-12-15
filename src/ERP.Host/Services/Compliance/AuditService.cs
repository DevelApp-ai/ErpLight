using ERP.Host.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The host audit store service (TDS v3.0 sections 10.1 and 10.4,
/// milestone M18): the storage-backed, tenant-scoped audit trail. Every
/// entry carries its retention class so the audit trail itself obeys
/// the retention policy table.
/// </summary>
public class AuditService : IAuditService
{
    private readonly ComplianceDbContext _database;
    private readonly ILogger<AuditService> _logger;

    public AuditService(ComplianceDbContext database, ILogger<AuditService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<AuditEntryRow> RecordAsync(
        string actor,
        string action,
        string module,
        string entity,
        Guid? recordId,
        string? payloadJson,
        Guid? tenantId,
        string? retentionClass,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(entity);

        var row = new AuditEntryRow
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Actor = actor,
            Action = action,
            Module = module,
            Entity = entity,
            RecordId = recordId,
            PayloadJson = payloadJson,
            RetentionClass = retentionClass,
            OccurredAtUtc = DateTime.UtcNow,
        };
        _database.AuditEntries.Add(row);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Audit: recorded {Action} on {Module}.{Entity} by {Actor}",
            action, module, entity, actor);
        return row;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AuditEntryRow>> ListAsync(
        Guid? tenantId,
        string? module,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "The audit list limit must be positive.");
        }

        var query = _database.AuditEntries.AsQueryable();
        if (tenantId is Guid tenant)
        {
            query = query.Where(entry => entry.TenantId == tenant);
        }

        if (!string.IsNullOrWhiteSpace(module))
        {
            query = query.Where(entry => entry.Module == module);
        }

        return await query
            .OrderByDescending(entry => entry.OccurredAtUtc)
            .ThenBy(entry => entry.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }
}
