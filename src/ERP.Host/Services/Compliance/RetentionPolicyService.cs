using ERP.Compliance;
using ERP.Host.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The retention policy service over compliance.retention_policy (TDS
/// v3.0 sections 4.3 and 10.1, milestone M18): one row per class code,
/// upserts replace in place, and every read resolves through the
/// ERP.Compliance primitives so the policy semantics and their tests can
/// never drift apart from the table.
/// </summary>
public class RetentionPolicyService : IRetentionPolicyService
{
    private readonly ComplianceDbContext _database;
    private readonly ILogger<RetentionPolicyService> _logger;

    public RetentionPolicyService(ComplianceDbContext database, ILogger<RetentionPolicyService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task UpsertAsync(
        string retentionClass,
        int retentionDays,
        string? legalBasis = null,
        string? description = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(retentionClass))
        {
            throw new InvalidOperationException("the retention class must not be blank");
        }

        if (retentionDays < 0)
        {
            throw new InvalidOperationException(
                $"the retention period of class '{retentionClass}' must not be negative");
        }

        // Registry data: re-upserting a class replaces the policy in place.
        var row = await _database.RetentionPolicies.FirstOrDefaultAsync(
            candidate => candidate.RetentionClass == retentionClass,
            cancellationToken);
        if (row is null)
        {
            row = new RetentionPolicyRow { Id = Guid.NewGuid() };
            _database.RetentionPolicies.Add(row);
        }

        row.RetentionClass = retentionClass;
        row.RetentionDays = retentionDays;
        row.LegalBasis = legalBasis;
        row.Description = description;
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Compliance: retention policy '{RetentionClass}' keeps {RetentionDays} days",
            retentionClass, retentionDays);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RetentionPolicy>> ListAsync(CancellationToken cancellationToken = default)
    {
        var rows = await _database.RetentionPolicies
            .AsNoTracking()
            .OrderBy(row => row.RetentionClass)
            .ToListAsync(cancellationToken);
        return rows.Select(row => new RetentionPolicy(
            row.RetentionClass, row.RetentionDays, row.LegalBasis, row.Description)).ToList();
    }

    /// <inheritdoc />
    public async Task<RetentionEvaluation> EvaluateAsync(
        string retentionClass,
        DateOnly createdOn,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(retentionClass))
        {
            throw new KeyNotFoundException("the retention class must not be blank");
        }

        var row = await _database.RetentionPolicies.AsNoTracking().FirstOrDefaultAsync(
            candidate => candidate.RetentionClass == retentionClass,
            cancellationToken);
        if (row is null)
        {
            throw new KeyNotFoundException($"no retention policy is registered for class '{retentionClass}'");
        }

        return RetentionClock.Evaluate(
            new RetentionPolicyTable(new[]
            {
                new RetentionPolicy(row.RetentionClass, row.RetentionDays, row.LegalBasis, row.Description)
            }),
            retentionClass,
            createdOn);
    }
}
