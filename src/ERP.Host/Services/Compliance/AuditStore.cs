using System.Text.Json;
using System.Text.Json.Nodes;
using ERP.Host.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The audit store over compliance.audit_entry (TDS v3.0 sections 10.1 to
/// 10.4, milestone M18): appends are small and frequent, queries serve
/// the compliance export and the regulator timelines. The store is
/// tenant-scoped: every append and query carries the tenant scope, and
/// payloads serialize camelCase to match the wire documents.
/// </summary>
public class AuditStore : IAuditStore
{
    // Web defaults keep the stored payload documents camelCase, the same
    // convention the other registry stores use.
    private static readonly JsonSerializerOptions Serialization = new(JsonSerializerDefaults.Web);

    private readonly ComplianceDbContext _database;
    private readonly ILogger<AuditStore> _logger;

    public AuditStore(ComplianceDbContext database, ILogger<AuditStore> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<AuditEntry> AppendAsync(
        Guid? tenantId,
        string actor,
        string action,
        string entityType,
        string entityId,
        JsonObject? payload = null,
        string? retentionClass = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);

        var entry = new AuditEntry
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OccurredAtUtc = DateTime.UtcNow,
            Actor = actor,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            PayloadJson = payload is null ? null : payload.ToJsonString(Serialization),
            RetentionClass = retentionClass,
        };
        _database.AuditEntries.Add(entry);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogDebug(
            "Compliance: audit entry {Action} on {EntityType} {EntityId} (tenant {TenantId})",
            action, entityType, entityId, tenantId);
        return entry;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AuditEntry>> QueryAsync(
        Guid? tenantId = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        string? entityType = null,
        CancellationToken cancellationToken = default)
    {
        var query = _database.AuditEntries.AsNoTracking()
            .Where(entry => entry.TenantId == tenantId);
        if (fromUtc is not null)
        {
            query = query.Where(entry => entry.OccurredAtUtc >= fromUtc);
        }

        if (toUtc is not null)
        {
            query = query.Where(entry => entry.OccurredAtUtc <= toUtc);
        }

        if (!string.IsNullOrWhiteSpace(entityType))
        {
            query = query.Where(entry => entry.EntityType == entityType);
        }

        var entries = await query
            .OrderBy(entry => entry.OccurredAtUtc)
            .ThenBy(entry => entry.Id)
            .ToListAsync(cancellationToken);
        return entries;
    }
}
