using ERP.Host.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The host incident register service (TDS v3.0 sections 10.2 and
/// 10.3, milestone M18): NIS2 and DORA share one register, the field
/// sets are regulation-specific per the section 10.3 design note. The
/// NIS2 Article 21 clock is computed at registration in day
/// granularity (24h early warning, 72h notification, 1-month final
/// report); the exact-hour timelines and the RTS 2025/301 templates are
/// export-time formatting concerns, not register state. Every write
/// lands in the audit store through the part 2 audit surface.
/// </summary>
public class IncidentService : IIncidentService
{
    private const string EarlyWarningStep = "early-warning";
    private const string NotificationStep = "notification";
    private const string FinalReportStep = "final-report";

    private readonly ComplianceDbContext _database;
    private readonly IAuditService _audit;
    private readonly ILogger<IncidentService> _logger;

    public IncidentService(
        ComplianceDbContext database,
        IAuditService audit,
        ILogger<IncidentService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<IncidentRow> RegisterIncidentAsync(
        string module,
        string title,
        string severity,
        DateOnly detectedOn,
        string? description,
        Guid? tenantId,
        string? doraClassification,
        string registeredBy,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(severity);
        ArgumentException.ThrowIfNullOrWhiteSpace(registeredBy);

        var row = new IncidentRow
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Module = module,
            Title = title,
            Severity = severity,
            DetectedOn = detectedOn,
            Description = description,
            EarlyWarningDueOn = detectedOn.AddDays(1),
            NotificationDueOn = detectedOn.AddDays(3),
            FinalReportDueOn = detectedOn.AddMonths(1),
            Nis2Status = "detected",
            DoraClassification = string.IsNullOrWhiteSpace(doraClassification) ? null : doraClassification,
            DoraStatus = string.IsNullOrWhiteSpace(doraClassification) ? null : "classified",
            DoraReportDueOn = string.IsNullOrWhiteSpace(doraClassification) ? null : detectedOn.AddDays(1),
            RegisteredBy = registeredBy,
            CreatedAtUtc = DateTime.UtcNow,
        };
        _database.Incidents.Add(row);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Incidents: registered {Severity} incident {IncidentId} on {Module} (detected {DetectedOn}, DORA {Dora})",
            severity, row.Id, module, detectedOn, row.DoraClassification ?? "-");
        await _audit.RecordAsync(
            registeredBy, "incident-registered", module, "incident", row.Id, row.Description, tenantId, "compliance-log",
            cancellationToken);
        return row;
    }

    /// <inheritdoc />
    public async Task<IncidentRow> GetIncidentAsync(Guid incidentId, CancellationToken cancellationToken = default)
    {
        var row = await _database.Incidents.FirstOrDefaultAsync(
            incident => incident.Id == incidentId, cancellationToken);
        if (row is null)
        {
            throw new KeyNotFoundException("The incident '" + incidentId + "' is unknown.");
        }

        return row;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<IncidentRow>> ListIncidentsAsync(
        Guid? tenantId, CancellationToken cancellationToken = default)
    {
        var query = _database.Incidents.AsQueryable();
        if (tenantId is Guid tenant)
        {
            query = query.Where(incident => incident.TenantId == tenant);
        }

        return await query
            .OrderByDescending(incident => incident.DetectedOn)
            .ThenBy(incident => incident.Id)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<IncidentOverdue>> ListOverdueAsync(
        DateOnly today,
        Guid? tenantId,
        CancellationToken cancellationToken = default)
    {
        var incidents = await ListIncidentsAsync(tenantId, cancellationToken);
        var overdue = new List<IncidentOverdue>();
        foreach (var incident in incidents)
        {
            // The NIS2 clock: the first pending step past its due day.
            if (incident.Nis2Status == "detected" && incident.EarlyWarningDueOn <= today)
            {
                overdue.Add(new IncidentOverdue(incident, EarlyWarningStep, incident.EarlyWarningDueOn));
            }
            else if (incident.Nis2Status == "early-warning-sent" && incident.NotificationDueOn <= today)
            {
                overdue.Add(new IncidentOverdue(incident, NotificationStep, incident.NotificationDueOn));
            }
            else if (incident.Nis2Status == "notified" && incident.FinalReportDueOn <= today)
            {
                overdue.Add(new IncidentOverdue(incident, FinalReportStep, incident.FinalReportDueOn));
            }

            // The DORA clock is independent: a classified incident can be
            // overdue for DORA even while its NIS2 steps are still in
            // order.
            if (incident.DoraClassification is not null
                && incident.DoraStatus == "classified"
                && incident.DoraReportDueOn <= today)
            {
                overdue.Add(new IncidentOverdue(incident, "dora-initial-notification", incident.DoraReportDueOn!.Value));
            }
        }

        return overdue;
    }

    /// <inheritdoc />
    public async Task<IncidentRow> MarkNis2ReportedAsync(
        Guid incidentId,
        string step,
        string by,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(by);

        var (expectedStatus, nextStatus) = step switch
        {
            EarlyWarningStep => ("detected", "early-warning-sent"),
            NotificationStep => ("early-warning-sent", "notified"),
            FinalReportStep => ("notified", "final-report-sent"),
            _ => throw new ArgumentException("The step '" + step + "' is not a NIS2 reporting step.")
        };

        var incident = await GetIncidentAsync(incidentId, cancellationToken);
        if (incident.Nis2Status != expectedStatus)
        {
            throw new InvalidOperationException(
                "The NIS2 reporting step '" + step + "' cannot follow status '" + incident.Nis2Status + "'.");
        }

        incident.Nis2Status = nextStatus;
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Incidents: {IncidentId} NIS2 step '{Step}' sent by {By}", incidentId, step, by);
        await _audit.RecordAsync(
            by, "nis2-" + step + "-sent", incident.Module, "incident", incident.Id, null, incident.TenantId, "compliance-log",
            cancellationToken);
        return incident;
    }

    /// <inheritdoc />
    public async Task<IncidentRow> MarkDoraReportedAsync(
        Guid incidentId,
        string by,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(by);

        var incident = await GetIncidentAsync(incidentId, cancellationToken);
        if (incident.DoraClassification is null || incident.DoraStatus is null)
        {
            throw new InvalidOperationException(
                "The incident '" + incidentId + "' is not classified as a DORA incident.");
        }

        if (incident.DoraStatus != "classified")
        {
            throw new InvalidOperationException(
                "The DORA initial notification for incident '" + incidentId + "' was already sent.");
        }

        incident.DoraStatus = "notified";
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Incidents: {IncidentId} DORA initial notification sent by {By}", incidentId, by);
        await _audit.RecordAsync(
            by, "dora-initial-notification-sent", incident.Module, "incident", incident.Id, null, incident.TenantId, "compliance-log",
            cancellationToken);
        return incident;
    }
}
