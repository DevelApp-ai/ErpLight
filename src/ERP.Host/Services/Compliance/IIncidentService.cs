using ERP.Host.Data;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The incident register surface (TDS v3.0 sections 10.2 and 10.3,
/// milestone M18): one incident register carrying both regulation field
/// sets. Registration computes the NIS2 Article 21 reporting clock (24h
/// early warning, 72h notification, 1-month final report) and, for
/// DORA-classified incidents, the DORA initial-notification clock;
/// the reporting steps advance in order and the overdue query serves
/// the regulator view.
/// </summary>
public interface IIncidentService
{
    /// <summary>
    /// Registers an incident with its computed NIS2 clock (and the DORA
    /// clock when a DORA classification is given) and records the
    /// registration in the audit store.
    /// </summary>
    /// <exception cref="ArgumentException">Module, title, severity or the registering actor is blank.</exception>
    Task<IncidentRow> RegisterIncidentAsync(
        string module,
        string title,
        string severity,
        DateOnly detectedOn,
        string? description,
        Guid? tenantId,
        string? doraClassification,
        string registeredBy,
        CancellationToken cancellationToken = default);

    /// <summary>Gets one incident.</summary>
    /// <exception cref="KeyNotFoundException">The incident is unknown.</exception>
    Task<IncidentRow> GetIncidentAsync(Guid incidentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists incidents newest first; a tenant id lists only that
    /// tenant's incidents.
    /// </summary>
    Task<IReadOnlyList<IncidentRow>> ListIncidentsAsync(Guid? tenantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the overdue reporting steps per regulation: the first
    /// pending NIS2 step past its due day, and the pending DORA initial
    /// notification past its due day. One incident can appear for both
    /// regulations.
    /// </summary>
    Task<IReadOnlyList<IncidentOverdue>> ListOverdueAsync(
        DateOnly today,
        Guid? tenantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks one NIS2 reporting step as sent. The steps must be sent in
    /// order: early-warning, then notification, then final-report.
    /// </summary>
    /// <exception cref="ArgumentException">The step is not a NIS2 reporting step.</exception>
    /// <exception cref="KeyNotFoundException">The incident is unknown.</exception>
    /// <exception cref="InvalidOperationException">The step cannot follow the current status.</exception>
    Task<IncidentRow> MarkNis2ReportedAsync(
        Guid incidentId,
        string step,
        string by,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks the DORA initial notification as sent. Refuses incidents
    /// without a DORA classification and already-notified incidents.
    /// </summary>
    /// <exception cref="KeyNotFoundException">The incident is unknown.</exception>
    /// <exception cref="InvalidOperationException">The incident is not a classified DORA incident, or is already notified.</exception>
    Task<IncidentRow> MarkDoraReportedAsync(
        Guid incidentId,
        string by,
        CancellationToken cancellationToken = default);
}

/// <summary>One overdue reporting step of an incident, per regulation.</summary>
/// <param name="Incident">The incident with the pending step.</param>
/// <param name="DueStep">The pending step: early-warning, notification, final-report or dora-initial-notification.</param>
/// <param name="DueOn">The day the step was due.</param>
public sealed record IncidentOverdue(IncidentRow Incident, string DueStep, DateOnly DueOn);
