using ERP.Host.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The host compliance pack service (TDS v3.0 section 10.5, milestone
/// M18 part 4): assembles the part 2 GDPR sections (data map,
/// retention table, legal holds, erasure evidence) and the part 3
/// registers (incidents with their overdue steps, risks, controls, ICT
/// services, AI capabilities) into one export bundle, plus the audit
/// summary. Every section is read live on demand; the pack is never
/// persisted, so an export always shows the current state. Tenant
/// scoping follows each section's own semantics (for example, a tenant
/// also sees the tenant-agnostic legal holds).
/// </summary>
public class CompliancePackService : ICompliancePackService
{
    private const int RecentAuditEntries = 20;

    private readonly ComplianceDbContext _database;
    private readonly IDataMapService _dataMap;
    private readonly IIncidentService _incidents;
    private readonly IRiskRegisterService _risks;
    private readonly IIctRegisterService _ict;
    private readonly IAiRegisterService _ai;
    private readonly ILogger<CompliancePackService> _logger;

    public CompliancePackService(
        ComplianceDbContext database,
        IDataMapService dataMap,
        IIncidentService incidents,
        IRiskRegisterService risks,
        IIctRegisterService ict,
        IAiRegisterService ai,
        ILogger<CompliancePackService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _dataMap = dataMap ?? throw new ArgumentNullException(nameof(dataMap));
        _incidents = incidents ?? throw new ArgumentNullException(nameof(incidents));
        _risks = risks ?? throw new ArgumentNullException(nameof(risks));
        _ict = ict ?? throw new ArgumentNullException(nameof(ict));
        _ai = ai ?? throw new ArgumentNullException(nameof(ai));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<CompliancePack> GenerateAsync(
        Guid? tenantId = null, CancellationToken cancellationToken = default)
    {
        // The GDPR sections: the map is generated from the registry, the
        // rest is read from the compliance schema with each section's own
        // tenant semantics.
        var dataMap = await _dataMap.GenerateAsync(tenantId, cancellationToken);
        var retentionPolicies = await _database.RetentionPolicies
            .OrderBy(policy => policy.RetentionClass)
            .ToListAsync(cancellationToken);
        var holds = _database.LegalHolds.AsQueryable();
        if (tenantId is Guid tenant)
        {
            holds = holds.Where(row => row.TenantId == tenant || row.TenantId == null);
        }

        var legalHolds = await holds
            .OrderBy(row => row.Module)
            .ThenBy(row => row.Entity)
            .ToListAsync(cancellationToken);

        var erasureRequestsQuery = _database.ErasureRequests.AsQueryable();
        if (tenantId is Guid tenantScope)
        {
            erasureRequestsQuery = erasureRequestsQuery.Where(row => row.TenantId == tenantScope);
        }

        var erasureRequests = await erasureRequestsQuery
            .OrderByDescending(row => row.RequestedAtUtc)
            .ThenBy(row => row.Id)
            .ToListAsync(cancellationToken);

        // The part 3 registers through their services, so the pack and
        // the API surfaces can never drift apart.
        var incidents = await _incidents.ListIncidentsAsync(tenantId, cancellationToken);
        var generatedOn = DateOnly.FromDateTime(DateTime.UtcNow);
        var overdueSteps = await _incidents.ListOverdueAsync(generatedOn, tenantId, cancellationToken);
        var riskEntries = await _risks.ListRiskEntriesAsync(tenantId, cancellationToken);
        var controlAssessments = await _risks.ListAssessmentsAsync(tenantId, cancellationToken);
        var ictServices = await _ict.ListServicesAsync(tenantId, cancellationToken);
        var aiCapabilities = await _ai.ListAsync(tenantId, cancellationToken);

        // The audit summary: the total, the per-action counts and the
        // recent trail.
        var auditQuery = _database.AuditEntries.AsQueryable();
        if (tenantId is Guid auditTenant)
        {
            auditQuery = auditQuery.Where(entry => entry.TenantId == auditTenant);
        }

        var auditEntries = await auditQuery
            .OrderByDescending(entry => entry.OccurredAtUtc)
            .ThenBy(entry => entry.Id)
            .ToListAsync(cancellationToken);
        var actionCounts = auditEntries
            .GroupBy(entry => entry.Action)
            .Select(group => new CompliancePackActionCount(group.Key, group.Count()))
            .OrderByDescending(count => count.Count)
            .ThenBy(count => count.Action, StringComparer.Ordinal)
            .ToList();
        var auditSummary = new CompliancePackAuditSummary(
            auditEntries.Count, actionCounts, auditEntries.Take(RecentAuditEntries).ToList());

        _logger.LogInformation(
            "Compliance pack: generated for tenant {TenantId} ({Incidents} incidents, {ErasureRequests} erasure records, {AuditEntries} audit entries)",
            tenantId?.ToString() ?? "host", incidents.Count, erasureRequests.Count, auditEntries.Count);

        return new CompliancePack(
            tenantId,
            DateTimeOffset.UtcNow,
            generatedOn,
            dataMap,
            retentionPolicies,
            legalHolds,
            erasureRequests,
            incidents,
            overdueSteps,
            riskEntries,
            controlAssessments,
            ictServices,
            aiCapabilities,
            auditSummary);
    }
}
