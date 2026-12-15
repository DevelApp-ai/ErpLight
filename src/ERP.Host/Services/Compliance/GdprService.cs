using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ERP.Compliance;
using ERP.Host.Data;
using ERP.Host.Services.SchemaRegistry;
using ERP.SchemaRegistry;
using ERP.SharedKernel.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The GDPR service (TDS v3.0 section 10.1, milestone M18): the data map
/// derives from the active core schemas composed with their overlays, so
/// an annotation change in the registry changes the map; the erasure drill
/// plans with the ERP.Compliance planner and executes the section 10.1
/// defaults over the M16 party surfaces: contact mechanisms are
/// anonymized, relationships are tombstoned (end-dated and stripped of
/// attributes), legal-held entities are retained with the hold recorded,
/// and entities without a registered executor are deferred visibly instead
/// of silently. The SubjectErasedEvent reaches the secondary stores
/// (outbox history, backups by runbook) with the outbox id making
/// redelivery idempotent.
/// </summary>
public class GdprService : IGdprService
{
    // Web defaults with readable enum strings: the stored plan document
    // matches the wire documents, the same convention the rules registry
    // stores with.
    private static readonly JsonSerializerOptions Serialization = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly ComplianceDbContext _compliance;
    private readonly SchemaRegistryDbContext _registry;
    private readonly ISchemaRegistryService _schemaRegistry;
    private readonly ModelingDbContext _modeling;
    private readonly IAuditStore _audit;
    private readonly IIntegrationEventBus _eventBus;
    private readonly ILogger<GdprService> _logger;

    public GdprService(
        ComplianceDbContext compliance,
        SchemaRegistryDbContext registry,
        ISchemaRegistryService schemaRegistry,
        ModelingDbContext modeling,
        IAuditStore audit,
        IIntegrationEventBus eventBus,
        ILogger<GdprService> logger)
    {
        _compliance = compliance ?? throw new ArgumentNullException(nameof(compliance));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _schemaRegistry = schemaRegistry ?? throw new ArgumentNullException(nameof(schemaRegistry));
        _modeling = modeling ?? throw new ArgumentNullException(nameof(modeling));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<DataMapDocument> BuildDataMapAsync(
        Guid? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        // The map walks every entity that has an active core schema; the
        // effective composition carries the annotations (core and overlay
        // alike), so tenant overlays that add personal-data fields land in
        // the tenant's map too.
        var cores = await _registry.Entries.AsNoTracking()
            .Where(entry => entry.Layer == SchemaLayer.Core && entry.Status == SchemaEntryStatus.Active)
            .Select(entry => new { entry.Module, entry.Entity })
            .Distinct()
            .OrderBy(core => core.Module)
            .ThenBy(core => core.Entity)
            .ToListAsync(cancellationToken);

        var entries = new List<PersonalDataEntry>();
        foreach (var core in cores)
        {
            try
            {
                var effective = await _schemaRegistry.GetEffectiveSchemaAsync(
                    tenantId ?? Guid.Empty, core.Module, core.Entity, cancellationToken);
                entries.AddRange(PersonalDataMapBuilder.Build(core.Module, core.Entity, effective.Schema));
            }
            catch (SchemaCompositionConflictException)
            {
                // Refused merges never serve validation; the map skips
                // them and the inspector owns the conflict report.
                _logger.LogWarning(
                    "Compliance: data map skips {Module}/{Entity}: the composition has refused merges",
                    core.Module, core.Entity);
            }
        }

        return new DataMapDocument(tenantId, DateTimeOffset.UtcNow, entries);
    }

    /// <summary>
    /// Lists the erasure records of a tenant scope, newest first, with
    /// the stored plan and result documents.
    /// </summary>
    public async Task<IReadOnlyList<ErasureRecord>> ListErasureRecordsAsync(
        Guid? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        var records = await _compliance.ErasureRecords.AsNoTracking()
            .Where(record => record.TenantId == tenantId)
            .OrderByDescending(record => record.RequestedAtUtc)
            .ToListAsync(cancellationToken);
        return records;
    }

    /// <inheritdoc />
    public async Task<ErasureDrillResult> RunErasureDrillAsync(
        Guid subjectRef,
        Guid? tenantId = null,
        string actor = "gdpr-drill",
        CancellationToken cancellationToken = default)
    {
        if (subjectRef == Guid.Empty)
        {
            throw new InvalidOperationException("the erasure drill needs a subject reference");
        }

        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var plannedAt = new DateTimeOffset(now, TimeSpan.Zero);

        // Plan: the data map plus the tenant's active legal holds decide
        // the action per field; the planner records the reason for every
        // step so the audit trail explains itself.
        var dataMap = await BuildDataMapAsync(tenantId, cancellationToken);
        var holds = await _compliance.LegalHolds.AsNoTracking()
            .Where(hold => hold.ReleasedAtUtc == null && hold.TenantId == tenantId)
            .ToListAsync(cancellationToken);
        var heldSurfaces = holds.Select(hold => (hold.Module, hold.Entity)).ToHashSet();
        var plan = ErasurePlanner.Build(
            subjectRef.ToString(),
            tenantId,
            dataMap.Entries,
            (module, entity) => heldSurfaces.Contains((module, entity)),
            plannedAt);

        // Execute per entity over the M16 party surfaces. Steps group by
        // (module, entity): one group is executed, retained or deferred as
        // a whole, mirroring how the drill touches each table once.
        var executed = new JsonArray();
        var retained = new JsonArray();
        var deferred = new JsonArray();
        foreach (var group in plan.Steps.GroupBy(step => (step.Module, step.Entity)))
        {
            var action = group.First().Action;
            if (action == ErasureAction.Retain)
            {
                retained.Add(GroupResult(group.Key.Module, group.Key.Entity, "retained", null));
                continue;
            }

            switch (group.Key)
            {
                case ("party", "contactMechanism"):
                {
                    var affected = await AnonymizeContactMechanismsAsync(subjectRef, cancellationToken);
                    executed.Add(GroupResult(group.Key.Module, group.Key.Entity, "anonymized", affected));
                    break;
                }

                case ("party", "relationship"):
                {
                    var affected = await TombstoneRelationshipsAsync(subjectRef, today, cancellationToken);
                    executed.Add(GroupResult(group.Key.Module, group.Key.Entity, "tombstoned", affected));
                    break;
                }

                default:
                    deferred.Add(GroupResult(group.Key.Module, group.Key.Entity, "deferred", null));
                    break;
            }
        }

        await _modeling.SaveChangesAsync(cancellationToken);

        var result = new JsonObject
        {
            ["subjectRef"] = subjectRef.ToString(),
            ["tenantId"] = tenantId,
            ["executed"] = executed,
            ["retained"] = retained,
            ["deferred"] = deferred,
        };

        // Audit trail: one entry per entity group, so the trail names
        // exactly which surfaces the drill touched, held or deferred.
        foreach (var group in result["executed"]!.AsArray())
        {
            await AuditGroupAsync(tenantId, actor, group!.AsObject(), "erasure-drill", subjectRef, cancellationToken);
        }

        foreach (var group in result["retained"]!.AsArray())
        {
            await AuditGroupAsync(tenantId, actor, group!.AsObject(), "erasure-drill-retained", subjectRef, cancellationToken);
        }

        foreach (var group in result["deferred"]!.AsArray())
        {
            await AuditGroupAsync(tenantId, actor, group!.AsObject(), "erasure-drill-deferred", subjectRef, cancellationToken);
        }

        // The SubjectErasedEvent tells the secondary stores (outbox
        // history consumers, backup restore runbook) to reach their
        // copies of the subject's data.
        await _eventBus.PublishAsync(new SubjectErasedEvent
        {
            SubjectRef = subjectRef,
            TenantId = tenantId,
        }, cancellationToken);

        var record = new ErasureRecord
        {
            Id = Guid.NewGuid(),
            SubjectRef = subjectRef,
            TenantId = tenantId,
            Status = "completed",
            PlanJson = JsonSerializer.Serialize(plan, Serialization),
            ResultJson = result.ToJsonString(Serialization),
            RequestedAtUtc = now,
            CompletedAtUtc = DateTime.UtcNow,
        };
        _compliance.ErasureRecords.Add(record);
        await _compliance.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Compliance: erasure drill for subject {SubjectRef} completed (tenant {TenantId})",
            subjectRef, tenantId);
        return new ErasureDrillResult(record, plan, result);
    }

    private async Task<int> AnonymizeContactMechanismsAsync(Guid subjectRef, CancellationToken cancellationToken)
    {
        // Section 10.1: contact data is anonymized, the row stays for
        // referential integrity and the consent trail keeps its shape.
        var rows = await _modeling.ContactMechanisms
            .Where(mechanism => mechanism.PartyRef == subjectRef)
            .ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            row.Value = "anonymized";
        }

        return rows.Count;
    }

    private async Task<int> TombstoneRelationshipsAsync(
        Guid subjectRef,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        // Section 10.1: references are tombstoned, not deleted: the
        // relationship is end-dated to today and stripped of its
        // type-specific attributes, keeping the graph resolvable while
        // removing the subject's identifying detail.
        var rows = await _modeling.Relationships
            .Where(relationship => relationship.FromPartyRef == subjectRef
                || relationship.ToPartyRef == subjectRef)
            .ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            if (row.ValidTo is null || row.ValidTo > today)
            {
                row.ValidTo = today;
            }

            row.AttributesJson = null;
        }

        return rows.Count;
    }

    private async Task AuditGroupAsync(
        Guid? tenantId,
        string actor,
        JsonObject group,
        string action,
        Guid subjectRef,
        CancellationToken cancellationToken)
    {
        var module = (string?)group["module"];
        var entity = (string?)group["entity"];
        var outcome = (string?)group["outcome"];
        var affected = group["affected"] is JsonValue value && value.TryGetValue<int>(out var count)
            ? count
            : (int?)null;
        await _audit.AppendAsync(
            tenantId,
            actor,
            action,
            entity ?? string.Empty,
            subjectRef.ToString(),
            new JsonObject
            {
                ["module"] = module,
                ["entity"] = entity,
                ["outcome"] = outcome,
                ["affectedCount"] = affected,
            },
            null,
            cancellationToken);
    }

    private static JsonObject GroupResult(string module, string entity, string outcome, int? affected)
    {
        return new JsonObject
        {
            ["module"] = module,
            ["entity"] = entity,
            ["outcome"] = outcome,
            ["affectedCount"] = affected,
        };
    }
}
