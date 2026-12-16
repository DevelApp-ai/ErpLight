using ERP.Host.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The host resilience-testing records service (TDS v3.0 section 10.3,
/// milestone M20 part 3): the DORA resilience-testing programme
/// evidence, one row per executed scenario with its outcome and
/// findings. Every recording lands in the audit store.
/// </summary>
public class ResilienceTestService : IResilienceTestService
{
    private static readonly string[] Outcomes = { "passed", "partial", "failed" };

    private readonly ComplianceDbContext _database;
    private readonly IAuditService _audit;
    private readonly ILogger<ResilienceTestService> _logger;

    public ResilienceTestService(
        ComplianceDbContext database,
        IAuditService audit,
        ILogger<ResilienceTestService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<ResilienceTestRow> RecordTestAsync(
        string module,
        string scenarioName,
        string outcome,
        DateOnly testedOn,
        string testedBy,
        string? findingsJson,
        Guid? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(scenarioName);
        ArgumentException.ThrowIfNullOrWhiteSpace(outcome);
        ArgumentException.ThrowIfNullOrWhiteSpace(testedBy);
        var normalized = outcome.Trim().ToLowerInvariant();
        if (!Outcomes.Contains(normalized))
        {
            throw new ArgumentException(
                "The outcome must be one of: " + string.Join(", ", Outcomes) + ".");
        }

        var row = new ResilienceTestRow
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Module = module,
            ScenarioName = scenarioName,
            Outcome = normalized,
            TestedOn = testedOn,
            FindingsJson = findingsJson,
            TestedBy = testedBy,
            CreatedAtUtc = DateTime.UtcNow,
        };
        _database.ResilienceTests.Add(row);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Resilience tests: recorded {Scenario} on {Module} ({Outcome}, tested {TestedOn})",
            scenarioName, module, normalized, testedOn);
        await _audit.RecordAsync(
            testedBy, "resilience-test-recorded", module, "resilienceTest", row.Id, scenarioName, tenantId, "compliance-log",
            cancellationToken);
        return row;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ResilienceTestRow>> ListTestsAsync(
        Guid? tenantId, CancellationToken cancellationToken = default)
    {
        var query = _database.ResilienceTests.AsQueryable();
        if (tenantId is Guid tenant)
        {
            query = query.Where(row => row.TenantId == tenant);
        }

        return await query
            .OrderByDescending(row => row.TestedOn)
            .ThenBy(row => row.Id)
            .ToListAsync(cancellationToken);
    }
}
