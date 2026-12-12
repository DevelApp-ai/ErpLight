using ERP.Host.Data;
using ERP.ModelingPrimitives;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// The host contact mechanism service (TDS v3.0 section 6.6, milestone
/// M16): persists the party contact mechanisms in their own table and
/// delegates the rules to the ERP.ModelingPrimitives contact engine
/// (per-type format validation, the one-primary-per-type rule, the
/// channel consent record). Type codes are strings, so industry or
/// company overlays can register new channel types.
/// </summary>
public interface IContactMechanismService
{
    /// <summary>
    /// Adds a contact mechanism after the engine rules pass: the type's
    /// format validation and the one-primary-per-type rule evaluated
    /// against the party's existing mechanisms.
    /// </summary>
    /// <param name="partyRef">The owning party.</param>
    /// <param name="mechanism">The candidate mechanism.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The persisted mechanism row.</returns>
    /// <exception cref="InvalidOperationException">When a rule refuses the add, with the reason.</exception>
    Task<PartyContactMechanism> AddAsync(
        Guid partyRef,
        ContactMechanism mechanism,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the party's contact mechanisms.
    /// </summary>
    /// <param name="partyRef">The party.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The mechanism rows.</returns>
    Task<IReadOnlyList<PartyContactMechanism>> ListAsync(
        Guid partyRef, CancellationToken cancellationToken = default);
}
