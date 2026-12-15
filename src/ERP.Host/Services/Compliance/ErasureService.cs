using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ERP.Compliance;
using ERP.Host.Data;
using ERP.SharedKernel.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The host erasure service (TDS v3.0 section 10.1, milestone M18):
/// the GDPR erasure drill over the M16 party surfaces. The plan is
/// built with the ERP.Compliance planner from the subject's actual
/// rows: every contact mechanism becomes a contact step (anonymized,
/// the row stays for referential integrity), every relationship
/// carrying the party becomes an identifier step (the attribute payload
/// is tombstoned, the row stays resolvable). Legal holds retain whole
/// surfaces with the reason recorded. The request, the audit trail and
/// the SubjectErasedEvent together form the evidence that the erasure
/// reached every store it had to.
/// </summary>
public class ErasureService : IErasureService
{
    private const string PartyModule = "party";
    private const string ContactMechanismEntity = "contactMechanism";
    private const string RelationshipEntity = "relationship";
    private const string AnonymizedValue = "[anonymized]";
    private const string AuditRetentionClass = "compliance-log";

    private static readonly JsonSerializerOptions PlanOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ComplianceDbContext _compliance;
    private readonly ModelingDbContext _modeling;
    private readonly IIntegrationEventBus _eventBus;
    private readonly ILogger<ErasureService> _logger;

    public ErasureService(
        ComplianceDbContext compliance,
        ModelingDbContext modeling,
        IIntegrationEventBus eventBus,
        ILogger<ErasureService> logger)
    {
        _compliance = compliance ?? throw new ArgumentNullException(nameof(compliance));
        _modeling = modeling ?? throw new ArgumentNullException(nameof(modeling));
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<ErasureResult> ExecuteErasureAsync(
        Guid partyRef,
        Guid? tenantId,
        string requestedBy,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedBy);

        var mechanisms = await _modeling.ContactMechanisms
            .Where(mechanism => mechanism.PartyRef == partyRef)
            .OrderBy(mechanism => mechanism.Id)
            .ToListAsync(cancellationToken);
        var relationships = await _modeling.Relationships
            .Where(relationship => relationship.FromPartyRef == partyRef || relationship.ToPartyRef == partyRef)
            .OrderBy(relationship => relationship.Id)
            .ToListAsync(cancellationToken);
        var holds = await _compliance.LegalHolds.ToListAsync(cancellationToken);

        // A hold blocks erasure for its scope: tenant-agnostic holds block
        // every tenant, tenant-scoped holds only their own.
        bool IsHeld(string module, string entity)
            => holds.Any(hold => hold.Module == module && hold.Entity == entity
                && (hold.TenantId == null || hold.TenantId == tenantId));

        var entries = new List<PersonalDataEntry>();
        foreach (var mechanism in mechanisms)
        {
            entries.Add(new PersonalDataEntry(PartyModule, ContactMechanismEntity, "value", "contact", null, null));
        }

        foreach (var relationship in relationships)
        {
            entries.Add(new PersonalDataEntry(PartyModule, RelationshipEntity, "attributes", "identifier", null, null));
        }

        var plan = ErasurePlanner.Build(partyRef.ToString(), tenantId, entries, IsHeld, DateTimeOffset.UtcNow);

        var executed = 0;
        var retained = 0;
        foreach (var surface in plan.Steps.GroupBy(step => (step.Module, step.Entity)))
        {
            // The planner assigns one action per surface: every entry of a
            // surface carries the same category, and legal holds act on
            // whole surfaces.
            var action = surface.First().Action;
            if (action == ErasureAction.Retain)
            {
                retained += surface.Count();
                _compliance.AuditEntries.Add(AuditEntry(
                    requestedBy, "erasure-held", surface.Key.Module, surface.Key.Entity, partyRef, tenantId,
                    Payload(new JsonObject { ["reason"] = surface.First().Reason })));
                continue;
            }

            var affectedRows = 0;
            if (surface.Key.Entity == ContactMechanismEntity)
            {
                foreach (var mechanism in mechanisms)
                {
                    mechanism.Value = AnonymizedValue;
                    mechanism.ConsentBasis = null;
                    mechanism.ConsentGrantedOn = null;
                    mechanism.ConsentSource = null;
                    affectedRows++;
                }
            }
            else if (surface.Key.Entity == RelationshipEntity)
            {
                foreach (var relationship in relationships)
                {
                    relationship.AttributesJson = null;
                    affectedRows++;
                }
            }
            else
            {
                throw new InvalidOperationException(
                    "The erasure drill has no handler for the party surface '" + surface.Key.Entity + "'.");
            }

            executed += surface.Count();
            _compliance.AuditEntries.Add(AuditEntry(
                requestedBy, "erasure-" + ToActionName(action), surface.Key.Module, surface.Key.Entity, partyRef, tenantId,
                Payload(new JsonObject { ["affectedRows"] = affectedRows })));
        }

        var request = new ErasureRequestRow
        {
            Id = Guid.NewGuid(),
            PartyRef = partyRef,
            TenantId = tenantId,
            RequestedBy = requestedBy,
            Reason = reason,
            Status = "completed",
            PlanJson = JsonSerializer.Serialize(plan, PlanOptions),
            ExecutedSteps = executed,
            RetainedSteps = retained,
            RequestedAtUtc = DateTime.UtcNow,
            CompletedAtUtc = DateTime.UtcNow,
        };
        _compliance.ErasureRequests.Add(request);
        _compliance.AuditEntries.Add(AuditEntry(
            requestedBy, "subject-erased", PartyModule, "subject", partyRef, tenantId,
            Payload(new JsonObject
            {
                ["executedSteps"] = executed,
                ["retainedSteps"] = retained,
            })));

        await _modeling.SaveChangesAsync(cancellationToken);
        await _compliance.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Erasure: subject {PartyRef} drill completed ({Executed} executed, {Retained} retained)",
            partyRef, executed, retained);

        await _eventBus.PublishAsync(new SubjectErasedEvent
        {
            PartyRef = partyRef,
            TenantId = tenantId,
            RequestedBy = requestedBy,
            ExecutedSteps = executed,
            RetainedSteps = retained,
        }, cancellationToken);

        return new ErasureResult(request, plan);
    }

    /// <inheritdoc />
    public async Task<ErasureRequestRow> GetRequestAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        var row = await _compliance.ErasureRequests.FirstOrDefaultAsync(
            request => request.Id == requestId, cancellationToken);
        if (row is null)
        {
            throw new KeyNotFoundException("The erasure request '" + requestId + "' is unknown.");
        }

        return row;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ErasureRequestRow>> ListRequestsAsync(
        Guid? tenantId, CancellationToken cancellationToken = default)
    {
        var query = _compliance.ErasureRequests.AsQueryable();
        if (tenantId is Guid tenant)
        {
            query = query.Where(request => request.TenantId == tenant);
        }

        return await query
            .OrderByDescending(request => request.RequestedAtUtc)
            .ThenBy(request => request.Id)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<LegalHoldRow> AddLegalHoldAsync(
        string module,
        string entity,
        Guid? tenantId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(entity);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        var existing = await _compliance.LegalHolds.FirstOrDefaultAsync(
            hold => hold.Module == module && hold.Entity == entity && hold.TenantId == tenantId,
            cancellationToken);
        if (existing is not null)
        {
            throw new InvalidOperationException(
                "A legal hold already exists for '" + module + "." + entity + "'.");
        }

        var row = new LegalHoldRow
        {
            Id = Guid.NewGuid(),
            Module = module,
            Entity = entity,
            TenantId = tenantId,
            Reason = reason,
            CreatedAtUtc = DateTime.UtcNow,
        };
        _compliance.LegalHolds.Add(row);
        await _compliance.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Legal hold: {Module}.{Entity} held ({Reason})", module, entity, reason);
        return row;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<LegalHoldRow>> ListLegalHoldsAsync(
        Guid? tenantId, CancellationToken cancellationToken = default)
    {
        var query = _compliance.LegalHolds.AsQueryable();
        if (tenantId is Guid tenant)
        {
            // A tenant sees its own holds plus the tenant-agnostic ones.
            query = query.Where(hold => hold.TenantId == tenant || hold.TenantId == null);
        }

        return await query
            .OrderBy(hold => hold.Module)
            .ThenBy(hold => hold.Entity)
            .ToListAsync(cancellationToken);
    }

    private static string ToActionName(ErasureAction action)
        => action switch
        {
            ErasureAction.Anonymize => "anonymize",
            ErasureAction.Tombstone => "tombstone",
            ErasureAction.Delete => "delete",
            _ => "retain"
        };

    private static string Payload(JsonObject payload) => payload.ToJsonString();

    private static AuditEntryRow AuditEntry(
        string actor,
        string action,
        string module,
        string entity,
        Guid recordId,
        Guid? tenantId,
        string payloadJson)
        => new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Actor = actor,
            Action = action,
            Module = module,
            Entity = entity,
            RecordId = recordId,
            PayloadJson = payloadJson,
            RetentionClass = AuditRetentionClass,
            OccurredAtUtc = DateTime.UtcNow,
        };
}
