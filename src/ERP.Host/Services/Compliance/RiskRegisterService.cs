using ERP.Host.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The host risk register service (TDS v3.0 section 10.2, milestone
/// M18): module risk entries with their control status and the control
/// self-assessment checklists, both persisted in the compliance schema
/// and both recorded in the audit store through the part 2 audit
/// surface.
/// </summary>
public class RiskRegisterService : IRiskRegisterService
{
    private static readonly string[] ControlStatuses = { "planned", "implemented", "verified" };
    private static readonly string[] AssessmentStatuses = { "effective", "partial", "missing" };

    private readonly ComplianceDbContext _database;
    private readonly IAuditService _audit;
    private readonly ILogger<RiskRegisterService> _logger;

    public RiskRegisterService(
        ComplianceDbContext database,
        IAuditService audit,
        ILogger<RiskRegisterService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<RiskEntryRow> AddRiskEntryAsync(
        string module,
        string riskCode,
        string description,
        string controlStatus,
        Guid? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(riskCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        var status = NormalizeStatus(controlStatus, ControlStatuses, "control status");

        var existing = await _database.RiskEntries.FirstOrDefaultAsync(
            entry => entry.Module == module && entry.RiskCode == riskCode && entry.TenantId == tenantId,
            cancellationToken);
        if (existing is not null)
        {
            throw new InvalidOperationException(
                "The risk '" + riskCode + "' is already registered for module '" + module + "'.");
        }

        var row = new RiskEntryRow
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Module = module,
            RiskCode = riskCode,
            Description = description,
            ControlStatus = status,
            CreatedAtUtc = DateTime.UtcNow,
        };
        _database.RiskEntries.Add(row);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Risk register: added {RiskCode} for {Module} (control {ControlStatus})", riskCode, module, status);
        await _audit.RecordAsync(
            "compliance-service", "risk-entry-registered", module, "riskEntry", row.Id, description, tenantId, "compliance-log",
            cancellationToken);
        return row;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RiskEntryRow>> ListRiskEntriesAsync(
        Guid? tenantId, CancellationToken cancellationToken = default)
    {
        var query = _database.RiskEntries.AsQueryable();
        if (tenantId is Guid tenant)
        {
            query = query.Where(entry => entry.TenantId == tenant);
        }

        return await query
            .OrderBy(entry => entry.Module)
            .ThenBy(entry => entry.RiskCode)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ControlAssessmentRow> AssessControlAsync(
        string module,
        string controlName,
        string status,
        DateOnly assessedOn,
        string assessedBy,
        string? evidenceJson,
        Guid? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(controlName);
        ArgumentException.ThrowIfNullOrWhiteSpace(assessedBy);
        var normalized = NormalizeStatus(status, AssessmentStatuses, "assessment status");

        var row = new ControlAssessmentRow
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Module = module,
            ControlName = controlName,
            Status = normalized,
            AssessedOn = assessedOn,
            AssessedBy = assessedBy,
            EvidenceJson = evidenceJson,
            CreatedAtUtc = DateTime.UtcNow,
        };
        _database.ControlAssessments.Add(row);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Risk register: control {ControlName} on {Module} assessed {Status} by {AssessedBy}",
            controlName, module, normalized, assessedBy);
        await _audit.RecordAsync(
            assessedBy, "control-assessed", module, "controlAssessment", row.Id, evidenceJson, tenantId, "compliance-log",
            cancellationToken);
        return row;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ControlAssessmentRow>> ListAssessmentsAsync(
        Guid? tenantId, CancellationToken cancellationToken = default)
    {
        var query = _database.ControlAssessments.AsQueryable();
        if (tenantId is Guid tenant)
        {
            query = query.Where(assessment => assessment.TenantId == tenant);
        }

        return await query
            .OrderByDescending(assessment => assessment.AssessedOn)
            .ThenBy(assessment => assessment.Id)
            .ToListAsync(cancellationToken);
    }

    private static string NormalizeStatus(string status, string[] allowed, string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(status);
        var match = allowed.FirstOrDefault(candidate =>
            string.Equals(candidate, status.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw new ArgumentException(
                "The " + label + " must be one of: " + string.Join(", ", allowed) + ".");
        }

        return match;
    }
}
