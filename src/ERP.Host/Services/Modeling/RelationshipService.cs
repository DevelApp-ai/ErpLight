using System.Text.Json.Nodes;
using ERP.Host.Data;
using ERP.ModelingPrimitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// The host relationship service (TDS v3.0 section 6.3, milestone M16):
/// the storage-backed type registry and the temporal relationship rows.
/// Every write delegates the rules to the relationships engine: the
/// self-relationship and period checks, the inclusive-bounds overlap
/// rule (the in-process mirror of the storage exclusion constraint) and
/// the cardinality maximum from the type registry.
/// </summary>
public class RelationshipService : IRelationshipService
{
    private readonly ModelingDbContext _database;
    private readonly ILogger<RelationshipService> _logger;

    public RelationshipService(ModelingDbContext database, ILogger<RelationshipService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<PartyRelationshipType> RegisterTypeAsync(
        string code,
        string? inverseCode = null,
        int? maxCardinality = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new InvalidOperationException("the relationship type code is required");
        }

        var existing = await _database.RelationshipTypes.FirstOrDefaultAsync(
            t => t.Code == code, cancellationToken);
        var row = existing ?? new PartyRelationshipType { Code = code };
        row.InverseCode = inverseCode;
        row.MaxCardinality = maxCardinality;
        if (existing is null)
        {
            _database.RelationshipTypes.Add(row);
        }

        await _database.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Relationships: registered type '{TypeCode}'", code);
        return row;
    }

    /// <inheritdoc />
    public async Task<PartyRelationship> AddRelationshipAsync(
        Relationship relationship,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(relationship);

        var type = await _database.RelationshipTypes.FirstOrDefaultAsync(
            t => t.Code == relationship.TypeCode, cancellationToken)
            ?? throw new KeyNotFoundException(
                $"relationship type '{relationship.TypeCode}' is not registered");

        var validation = Relationships.Validate(relationship);
        if (!validation.Allowed)
        {
            throw new InvalidOperationException(validation.Reason);
        }

        // The overlap rule with inclusive bounds: the same directed pair
        // may not hold two relationships of the same type whose periods
        // share a day. The storage exclusion constraint mirrors this at
        // DB scale; the in-process check keeps the refusal and its reason
        // in one place.
        var samePair = await _database.Relationships
            .Where(r => r.FromPartyRef == relationship.FromPartyRef
                && r.ToPartyRef == relationship.ToPartyRef
                && r.TypeCode == relationship.TypeCode)
            .ToListAsync(cancellationToken);
        if (samePair.Any(r => Relationships.Overlaps(
                r.ValidFrom, r.ValidTo, relationship.ValidFrom, relationship.ValidTo)))
        {
            throw new InvalidOperationException(
                $"the party pair already holds a '{relationship.TypeCode}' relationship overlapping this period");
        }

        var currentCount = await _database.Relationships.CountAsync(
            r => r.FromPartyRef == relationship.FromPartyRef && r.TypeCode == relationship.TypeCode,
            cancellationToken);
        var cardinality = Relationships.ValidateCardinality(TypeOf(type), currentCount);
        if (!cardinality.Allowed)
        {
            throw new InvalidOperationException(cardinality.Reason);
        }

        var row = new PartyRelationship
        {
            Id = Guid.NewGuid(),
            FromPartyRef = relationship.FromPartyRef,
            ToPartyRef = relationship.ToPartyRef,
            TypeCode = relationship.TypeCode,
            ValidFrom = relationship.ValidFrom,
            ValidTo = relationship.ValidTo,
            AttributesJson = relationship.Attributes?.ToJsonString(),
            CreatedAtUtc = DateTime.UtcNow,
        };
        _database.Relationships.Add(row);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Relationships: added {TypeCode} relationship {RelationshipId} ({From} -> {To})",
            relationship.TypeCode, row.Id, relationship.FromPartyRef, relationship.ToPartyRef);
        return row;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PartyRelationship>> ListEffectiveAsync(
        Guid partyRef,
        DateOnly on,
        CancellationToken cancellationToken = default)
    {
        var rows = await _database.Relationships
            .Where(r => (r.FromPartyRef == partyRef || r.ToPartyRef == partyRef)
                && r.ValidFrom <= on
                && (r.ValidTo == null || r.ValidTo >= on))
            .OrderBy(r => r.ValidFrom)
            .ToListAsync(cancellationToken);
        return rows;
    }

    /// <inheritdoc />
    public async Task<string> GetInverseAsync(
        string typeCode, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(typeCode))
        {
            throw new InvalidOperationException("the relationship type code is required");
        }

        var type = await _database.RelationshipTypes.FirstOrDefaultAsync(
            t => t.Code == typeCode, cancellationToken)
            ?? throw new KeyNotFoundException($"relationship type '{typeCode}' is not registered");
        return Relationships.InverseOf(TypeOf(type));
    }

    private static RelationshipType TypeOf(PartyRelationshipType row)
        => new(row.Code, row.InverseCode, row.MaxCardinality);
}
