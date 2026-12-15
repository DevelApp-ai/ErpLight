using ERP.Host.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The host AI register service (TDS v3.0 section 10.4, milestone
/// M18): the registry table of AI capabilities with tier, transparency
/// artifact and evaluation record. The transparency tier is the
/// designed home of the assistant suite; high-risk capabilities can be
/// recorded (e.g. a customer deployment crossing the boundary) so the
/// register answers the regulator question honestly; prohibited
/// capabilities are refused outright.
/// </summary>
public class AiRegisterService : IAiRegisterService
{
    private const string ProhibitedTier = "prohibited";

    private readonly ComplianceDbContext _database;
    private readonly IAuditService _audit;
    private readonly ILogger<AiRegisterService> _logger;

    public AiRegisterService(
        ComplianceDbContext database,
        IAuditService audit,
        ILogger<AiRegisterService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<AiRegisterRow> RegisterCapabilityAsync(
        string capability,
        string tier,
        string? transparencyArtifactRef,
        string? evaluationRecordJson,
        Guid? tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);
        ArgumentException.ThrowIfNullOrWhiteSpace(tier);
        var normalized = tier.Trim().ToLowerInvariant();
        if (normalized == ProhibitedTier)
        {
            throw new InvalidOperationException(
                "A prohibited AI capability cannot be registered: the system must not run.");
        }

        if (normalized != "transparency" && normalized != "high-risk")
        {
            throw new ArgumentException("The tier must be 'transparency' or 'high-risk'.");
        }

        var existing = await _database.AiEntries.FirstOrDefaultAsync(
            entry => entry.Capability == capability && entry.TenantId == tenantId, cancellationToken);
        if (existing is not null)
        {
            throw new InvalidOperationException(
                "The AI capability '" + capability + "' is already registered.");
        }

        var row = new AiRegisterRow
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Capability = capability,
            Tier = normalized,
            TransparencyArtifactRef = transparencyArtifactRef,
            EvaluationRecordJson = evaluationRecordJson,
            CreatedAtUtc = DateTime.UtcNow,
        };
        _database.AiEntries.Add(row);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "AI register: registered capability {Capability} (tier {Tier})", capability, normalized);
        await _audit.RecordAsync(
            "compliance-service", "ai-capability-registered", "compliance", "aiCapability", row.Id,
            evaluationRecordJson, tenantId, "compliance-log", cancellationToken);
        return row;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AiRegisterRow>> ListAsync(Guid? tenantId, CancellationToken cancellationToken = default)
    {
        var query = _database.AiEntries.AsQueryable();
        if (tenantId is Guid tenant)
        {
            query = query.Where(entry => entry.TenantId == tenant);
        }

        return await query
            .OrderBy(entry => entry.Capability)
            .ToListAsync(cancellationToken);
    }
}
