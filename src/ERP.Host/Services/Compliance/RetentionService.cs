using ERP.Compliance;
using ERP.Host.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The host retention service (TDS v3.0 section 10.1, milestone M18):
/// the retention policy table persisted in compliance.retention_policy
/// and the clock resolution through the ERP.Compliance RetentionClock.
/// Class codes are carried by x-erplight.retention annotations; the
/// table resolves them to keep periods.
/// </summary>
public class RetentionService : IRetentionService
{
    private readonly ComplianceDbContext _database;
    private readonly ILogger<RetentionService> _logger;

    public RetentionService(ComplianceDbContext database, ILogger<RetentionService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<RetentionPolicyRow> RegisterPolicyAsync(
        string retentionClass,
        int retentionDays,
        string? legalBasis = null,
        string? description = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(retentionClass);
        if (retentionDays < 0)
        {
            throw new InvalidOperationException(
                "The retention period of class '" + retentionClass + "' cannot be negative.");
        }

        var row = await _database.RetentionPolicies.FirstOrDefaultAsync(
            policy => policy.RetentionClass == retentionClass, cancellationToken);
        if (row is null)
        {
            row = new RetentionPolicyRow { RetentionClass = retentionClass };
            _database.RetentionPolicies.Add(row);
        }

        row.RetentionDays = retentionDays;
        row.LegalBasis = legalBasis;
        row.Description = description;
        row.UpdatedAtUtc = DateTime.UtcNow;
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Retention: class {RetentionClass} keeps {RetentionDays} day(s)",
            retentionClass, retentionDays);
        return row;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RetentionPolicyRow>> ListPoliciesAsync(CancellationToken cancellationToken = default)
        => await _database.RetentionPolicies
            .OrderBy(policy => policy.RetentionClass)
            .ToListAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<RetentionEvaluation> EvaluateAsync(
        string retentionClass,
        DateOnly createdOn,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(retentionClass);

        var rows = await _database.RetentionPolicies
            .OrderBy(policy => policy.RetentionClass)
            .ToListAsync(cancellationToken);
        var table = new RetentionPolicyTable(rows.Select(ToPolicy));

        return RetentionClock.Evaluate(table, retentionClass, createdOn);
    }

    private static RetentionPolicy ToPolicy(RetentionPolicyRow row)
        => new(row.RetentionClass, row.RetentionDays, row.LegalBasis, row.Description);
}
