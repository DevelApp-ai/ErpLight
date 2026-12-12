using ERP.Host.Data;
using ERP.ModelingPrimitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// The host contact mechanism service (TDS v3.0 section 6.6, milestone
/// M16): the storage-backed party contact mechanisms. Every write
/// delegates the rules to the contact engine: the per-type format
/// validation and the one-primary-per-type rule evaluated against the
/// party's existing mechanisms. Consent travels with the mechanism and
/// lands in its own columns, so the channel consent state is queryable.
/// </summary>
public class ContactMechanismService : IContactMechanismService
{
    private readonly ModelingDbContext _database;
    private readonly ILogger<ContactMechanismService> _logger;

    public ContactMechanismService(ModelingDbContext database, ILogger<ContactMechanismService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<PartyContactMechanism> AddAsync(
        Guid partyRef,
        ContactMechanism mechanism,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mechanism);

        var format = ContactMechanisms.ValidateFormat(mechanism.Type, mechanism.Value);
        if (!format.Allowed)
        {
            throw new InvalidOperationException(format.Reason);
        }

        // The one-primary-per-type rule runs against the party's existing
        // mechanisms plus the candidate, so the refusal names the conflict
        // before anything is saved.
        var existing = await _database.ContactMechanisms
            .Where(c => c.PartyRef == partyRef)
            .ToListAsync(cancellationToken);
        var candidates = existing.Select(ToMechanism).Append(mechanism).ToList();
        var primaries = ContactMechanisms.ValidatePrimaries(candidates);
        if (!primaries.Allowed)
        {
            throw new InvalidOperationException(primaries.Reason);
        }

        var row = new PartyContactMechanism
        {
            Id = Guid.NewGuid(),
            PartyRef = partyRef,
            Type = mechanism.Type,
            Value = mechanism.Value,
            IsPrimary = mechanism.IsPrimary,
            ConsentBasis = mechanism.Consent?.Basis,
            ConsentGrantedOn = mechanism.Consent?.GrantedOn,
            ConsentSource = mechanism.Consent?.Source,
            CreatedAtUtc = DateTime.UtcNow,
        };
        _database.ContactMechanisms.Add(row);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Contacts: added {Type} mechanism {MechanismId} for party {PartyRef}",
            mechanism.Type, row.Id, partyRef);
        return row;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PartyContactMechanism>> ListAsync(
        Guid partyRef, CancellationToken cancellationToken = default)
        => await _database.ContactMechanisms
            .Where(c => c.PartyRef == partyRef)
            .OrderBy(c => c.Type)
            .ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);

    private static ContactMechanism ToMechanism(PartyContactMechanism row)
        => new(
            row.Type,
            row.Value,
            row.IsPrimary,
            new ChannelConsent(row.ConsentBasis, row.ConsentGrantedOn, row.ConsentSource));
}
