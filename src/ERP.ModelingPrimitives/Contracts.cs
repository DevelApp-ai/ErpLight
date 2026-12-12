namespace ERP.ModelingPrimitives;

/// <summary>
/// A customer contract (TDS v3.0 section 6.9): a first-class entity, not
/// a PDF attachment. Parties connect through relationships (section 6.3),
/// term structures are schema-constrained, and renewal rules drive the
/// expiry guards.
/// </summary>
/// <param name="Id">The contract id.</param>
/// <param name="RelationshipRef">The relationship (section 6.3) connecting the parties; null when the parties are not modeled yet.</param>
/// <param name="TermSchemaRef">The reference to the schema-constrained term structure; null when the contract carries no typed terms.</param>
/// <param name="ValidFrom">The first effective day.</param>
/// <param name="ValidTo">The last effective day; null means open-ended.</param>
/// <param name="AutoRenew">True when the contract renews itself by rule.</param>
/// <param name="RenewalNoticeDays">How many days before expiry the automatic renewal decision must be made; null means no notice window.</param>
public sealed record Contract(
    Guid Id,
    Guid? RelationshipRef,
    string? TermSchemaRef,
    DateOnly ValidFrom,
    DateOnly? ValidTo = null,
    bool AutoRenew = false,
    int? RenewalNoticeDays = null);

/// <summary>
/// An obligation register entry (TDS v3.0 section 6.9): contract, party,
/// obligation type, due rule, status. Obligation monitoring (reminders,
/// escalations, blocked transitions) runs as Elsa workflows in M17; this
/// is the data it monitors.
/// </summary>
/// <param name="ContractRef">The contract the obligation belongs to.</param>
/// <param name="ObligationType">The obligation type code.</param>
/// <param name="DueOn">The due day, when already computed; null when the named rule computes it.</param>
/// <param name="DueRule">A named due rule the host evaluates (e.g. net-30 from delivery).</param>
/// <param name="Status">The obligation status; "open" by default.</param>
public sealed record Obligation(
    Guid ContractRef,
    string ObligationType,
    DateOnly? DueOn = null,
    string? DueRule = null,
    string Status = "open");

/// <summary>The outcome of a contract rule check.</summary>
/// <param name="Allowed">True when the operation passes the contract rules.</param>
/// <param name="Reason">Human-readable refusal reason; null when allowed.</param>
public sealed record ContractDecision(bool Allowed, string? Reason = null)
{
    /// <summary>A passing decision with no refusal reason.</summary>
    /// <returns>The allowed decision.</returns>
    public static ContractDecision Ok() => new(true);
}

/// <summary>
/// The contract and obligation rules (TDS v3.0 section 6.9): expiry
/// guards, renewal rules and blocked transitions (an order cannot ship
/// against an expired contract), plus the due-date queries obligation
/// monitoring consumes. The Elsa workflows of M17 trigger on the events
/// these rules identify.
/// </summary>
public static class Contracts
{
    /// <summary>True when the contract's validity period has ended before the given day.</summary>
    /// <param name="contract">The contract.</param>
    /// <param name="today">The day to test.</param>
    /// <returns>True when expired; open-ended contracts never expire.</returns>
    public static bool IsExpired(Contract contract, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(contract);

        return contract.ValidTo is not null && contract.ValidTo.Value < today;
    }

    /// <summary>The days remaining before expiry; negative when expired; null for open-ended contracts.</summary>
    /// <param name="contract">The contract.</param>
    /// <param name="today">The day to count from.</param>
    /// <returns>The day count until expiry.</returns>
    public static int? DaysUntilExpiry(Contract contract, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(contract);

        return contract.ValidTo is null ? null : contract.ValidTo.Value.DayNumber - today.DayNumber;
    }

    /// <summary>
    /// The blocked-transition guard: operations against a contract (an
    /// order shipping against a framework agreement) are refused once the
    /// contract has expired.
    /// </summary>
    /// <param name="contract">The contract the operation runs against.</param>
    /// <param name="today">The operation day.</param>
    /// <returns>The decision naming the expiry date, or the allowed decision.</returns>
    public static ContractDecision ValidateActiveOperation(Contract contract, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(contract);

        return IsExpired(contract, today)
            ? new ContractDecision(false,
                $"the contract expired on {contract.ValidTo!.Value:yyyy-MM-dd}; the operation is blocked until the contract is renewed")
            : ContractDecision.Ok();
    }

    /// <summary>
    /// The renewal guard: automatic renewal is decided inside the notice
    /// window; past the window (or without auto-renew) the decision needs
    /// a human, which the M17 escalations handle.
    /// </summary>
    /// <param name="contract">The contract.</param>
    /// <param name="today">The day the renewal decision runs.</param>
    /// <returns>The decision allowing the auto-renewal or refusing with the reason.</returns>
    public static ContractDecision EvaluateRenewal(Contract contract, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(contract);

        if (!contract.AutoRenew)
        {
            return new ContractDecision(false, "the contract does not renew automatically");
        }

        if (contract.ValidTo is null)
        {
            return new ContractDecision(false, "an open-ended contract has no renewal decision to make");
        }

        if (contract.RenewalNoticeDays is int notice)
        {
            var windowOpens = contract.ValidTo.Value.AddDays(-notice);
            if (today < windowOpens)
            {
                return new ContractDecision(false,
                    $"the renewal notice window opens on {windowOpens:yyyy-MM-dd} ({notice} days before expiry)");
            }
        }

        if (IsExpired(contract, today))
        {
            return new ContractDecision(false,
                $"the contract already expired on {contract.ValidTo!.Value:yyyy-MM-dd}; renewal needs a human decision");
        }

        return ContractDecision.Ok();
    }

    /// <summary>
    /// The obligations due for attention: open obligations whose due day
    /// is today or earlier. The M17 monitoring consumes this for reminders
    /// and escalations.
    /// </summary>
    /// <param name="obligations">The obligation register.</param>
    /// <param name="today">The day to test.</param>
    /// <returns>The due obligations, input order.</returns>
    public static IReadOnlyList<Obligation> FindDueObligations(IEnumerable<Obligation> obligations, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(obligations);

        return obligations
            .Where(o => string.Equals(o.Status, "open", StringComparison.Ordinal)
                && o.DueOn is not null && o.DueOn.Value <= today)
            .ToList();
    }
}
