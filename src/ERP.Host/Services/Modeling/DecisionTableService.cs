using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ERP.Host.Data;
using ERP.ModelingPrimitives;
using ERP.SharedKernel.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// The host decision-table service (TDS v3.0 section 6.7, milestone M17):
/// every version is stored as one rules.decision_table row whose jsonb
/// DefinitionJson is the full serialized table, and every read resolves
/// the effective table from the rows, so a re-registration takes effect
/// immediately. The tenant overlay prefers the tenant's published
/// versions over the shared base and takes the highest version within
/// the winning scope. Evaluations delegate to the ERP.ModelingPrimitives
/// evaluator, so the stored documents and the why-panel trace can never
/// drift apart.
/// </summary>
public class DecisionTableService : IDecisionTableService
{
    // Web defaults keep the wire documents camelCase and lenient; the enum
    // converter stores the hit policy and the match kinds as readable
    // strings, the same convention the plugin API surface uses.
    private static readonly JsonSerializerOptions Serialization = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly ModelingDbContext _database;
    private readonly IIntegrationEventBus _eventBus;
    private readonly ILogger<DecisionTableService> _logger;

    /// <summary>
    /// Creates the service; the host registers it with the modeling
    /// persistence context and the outbox event bus.
    /// </summary>
    public DecisionTableService(
        ModelingDbContext database,
        IIntegrationEventBus eventBus,
        ILogger<DecisionTableService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task RegisterAsync(DecisionTable table, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(table);

        // Registry data must not silently win: every validation issue is
        // joined into the refusal, and nothing is persisted or emitted.
        var issues = table.Validate();
        if (issues.Count > 0)
        {
            throw new InvalidOperationException(
                $"invalid decision table '{table.Code}': {string.Join("; ", issues)}");
        }

        var tenantId = ParseTenantId(table.TenantId);
        var definitionJson = JsonSerializer.Serialize(table, Serialization);

        // The (code, version, tenant) slot is replaceable registry data:
        // re-registering overwrites the stored definition in place.
        var row = await _database.DecisionTables.FirstOrDefaultAsync(
            candidate => candidate.Code == table.Code
                && candidate.Version == table.Version
                && candidate.TenantId == tenantId,
            cancellationToken);
        if (row is null)
        {
            row = new DecisionTableRow { Id = Guid.NewGuid() };
            _database.DecisionTables.Add(row);
        }

        row.Code = table.Code;
        row.Version = table.Version;
        row.TenantId = tenantId;
        row.IsPublished = table.IsPublished;
        row.DefinitionJson = definitionJson;
        row.CreatedAtUtc = DateTime.UtcNow;
        await _database.SaveChangesAsync(cancellationToken);

        // One outbox event per registration: consumers invalidate cached
        // definitions keyed on the outbox event id.
        await _eventBus.PublishAsync(new DecisionTableUpdatedEvent
        {
            Code = table.Code,
            Version = table.Version,
            TenantId = tenantId,
            IsPublished = table.IsPublished,
        }, cancellationToken);

        _logger.LogInformation(
            "Rules: registered decision table {Code} version {Version} (tenant {TenantId}, published {IsPublished})",
            table.Code, table.Version, tenantId, table.IsPublished);
    }

    /// <inheritdoc />
    public async Task<DecisionTable> GetEffectiveAsync(
        string code,
        Guid? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);

        var row = await ResolveRowAsync(code, tenantId, cancellationToken);
        var table = JsonSerializer.Deserialize<DecisionTable>(row.DefinitionJson, Serialization);
        if (table is null)
        {
            throw new InvalidOperationException(
                $"the stored definition of decision table '{row.Code}' is not a valid document");
        }

        return table;
    }

    /// <inheritdoc />
    public async Task<DecisionResult> EvaluateAsync(
        string code,
        JsonObject? instance,
        Guid? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        var table = await GetEffectiveAsync(code, tenantId, cancellationToken);
        return new DecisionTableEvaluator(table).Evaluate(instance);
    }

    private async Task<DecisionTableRow> ResolveRowAsync(
        string code,
        Guid? tenantId,
        CancellationToken cancellationToken)
    {
        // Both scopes load in one query; the overlay itself stays in
        // process so the rule reads as one place: tenant rows first,
        // then the shared base.
        var candidates = await _database.DecisionTables
            .Where(candidate => candidate.Code == code
                && candidate.IsPublished
                && (candidate.TenantId == tenantId || candidate.TenantId == null))
            .ToListAsync(cancellationToken);

        var tenantRows = candidates
            .Where(candidate => candidate.TenantId == tenantId)
            .OrderByDescending(candidate => candidate.Version)
            .ToList();
        if (tenantRows.Count > 0)
        {
            return tenantRows[0];
        }

        var baseRows = candidates
            .Where(candidate => candidate.TenantId == null)
            .OrderByDescending(candidate => candidate.Version)
            .ToList();
        if (baseRows.Count > 0)
        {
            return baseRows[0];
        }

        var scope = tenantId is null ? "the shared base scope" : $"tenant {tenantId}";
        throw new KeyNotFoundException(
            $"no published decision table '{code}' is registered for {scope}");
    }

    private static Guid? ParseTenantId(string? tenantId)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return null;
        }

        if (Guid.TryParse(tenantId, out var parsed))
        {
            return parsed;
        }

        throw new InvalidOperationException($"tenantId '{tenantId}' must be a GUID");
    }
}
