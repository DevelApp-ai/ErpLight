using ERP.Compliance;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The retention policy surface (TDS v3.0 sections 4.3 and 10.1, milestone
/// M18): the policy table the x-erplight.retention class codes resolve
/// against, and the retention clock that turns a record's creation date
/// into its deletion-due date.
/// </summary>
public interface IRetentionPolicyService
{
    /// <summary>
    /// Upserts one policy row: a second upsert of the same class replaces
    /// the row in place.
    /// </summary>
    /// <exception cref="InvalidOperationException">The class is blank or the keep period is negative.</exception>
    Task UpsertAsync(
        string retentionClass,
        int retentionDays,
        string? legalBasis = null,
        string? description = null,
        CancellationToken cancellationToken = default);

    /// <summary>Lists every policy in class order.</summary>
    Task<IReadOnlyList<RetentionPolicy>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Evaluates the retention state of one record from its class and
    /// creation date.
    /// </summary>
    /// <exception cref="KeyNotFoundException">The class is not in the table.</exception>
    Task<RetentionEvaluation> EvaluateAsync(
        string retentionClass,
        DateOnly createdOn,
        CancellationToken cancellationToken = default);
}
