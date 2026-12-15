using ERP.Compliance;
using ERP.Host.Data;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The retention policy surface (TDS v3.0 section 10.1, milestone M18):
/// the retention class table stored as data and the retention clock
/// that resolves a record's retention state into its DueOn deletion
/// date.
/// </summary>
public interface IRetentionService
{
    /// <summary>
    /// Upserts one retention policy row; re-registering a class
    /// replaces its period in place.
    /// </summary>
    /// <exception cref="ArgumentException">The retention class is blank.</exception>
    /// <exception cref="InvalidOperationException">The retention period is negative.</exception>
    Task<RetentionPolicyRow> RegisterPolicyAsync(
        string retentionClass,
        int retentionDays,
        string? legalBasis = null,
        string? description = null,
        CancellationToken cancellationToken = default);

    /// <summary>Lists the retention policies in class order.</summary>
    Task<IReadOnlyList<RetentionPolicyRow>> ListPoliciesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves a record's retention state: the governing policy and
    /// the DueOn date the retention clock runs out.
    /// </summary>
    /// <exception cref="KeyNotFoundException">The retention class is not registered.</exception>
    Task<RetentionEvaluation> EvaluateAsync(
        string retentionClass,
        DateOnly createdOn,
        CancellationToken cancellationToken = default);
}
