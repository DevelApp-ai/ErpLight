using System.Text.RegularExpressions;

namespace ERP.ModelingPrimitives;

/// <summary>
/// The base contact mechanism types (TDS v3.0 section 6.6). Types are string
/// codes, not an enum, so per-industry overlays can add mechanism types
/// (e.g. Health Care provider secure messaging) without code changes.
/// </summary>
public static class ContactMechanismTypes
{
    /// <summary>Email address.</summary>
    public const string Email = "email";

    /// <summary>Phone number.</summary>
    public const string Phone = "phone";

    /// <summary>Postal address, free-form value.</summary>
    public const string Address = "address";

    /// <summary>Social channel handle or URL.</summary>
    public const string Social = "social";

    /// <summary>Postal box.</summary>
    public const string PostalBox = "postal-box";

    /// <summary>The base type codes.</summary>
    public static readonly IReadOnlyList<string> Base = new[]
    {
        Email, Phone, Address, Social, PostalBox
    };
}

/// <summary>
/// Channel consent state (TDS v3.0 section 6.6): the legal basis, date and
/// source recorded per mechanism, supporting GDPR and e-privacy rules.
/// </summary>
/// <param name="Basis">The consent basis (e.g. opt-in, legitimate-interest); null or blank means no consent recorded.</param>
/// <param name="GrantedOn">The day consent was granted.</param>
/// <param name="Source">Where the consent came from (e.g. signup-form, import).</param>
public sealed record ChannelConsent(string? Basis = null, DateOnly? GrantedOn = null, string? Source = null)
{
    /// <summary>True when a non-blank consent basis is recorded.</summary>
    public bool HasConsent => !string.IsNullOrWhiteSpace(Basis);
}

/// <summary>
/// A contact mechanism of a party (TDS v3.0 section 6.6). Contact
/// mechanisms are GDPR-erasure targets and must be individually
/// addressable, so they live in their own table, never inline JSONB; the
/// schema component carries x-erplight.personal-data: contact.
/// </summary>
/// <param name="Type">The mechanism type code.</param>
/// <param name="Value">The mechanism value (address, number, handle).</param>
/// <param name="IsPrimary">Marks the party's primary mechanism of this type.</param>
/// <param name="Consent">The channel consent state.</param>
public sealed record ContactMechanism(
    string Type,
    string Value,
    bool IsPrimary = false,
    ChannelConsent? Consent = null);

/// <summary>The outcome of a contact mechanism rule check.</summary>
/// <param name="Allowed">True when the operation passes the contact rules.</param>
/// <param name="Reason">Human-readable refusal reason; null when allowed.</param>
public sealed record ContactDecision(bool Allowed, string? Reason = null)
{
    /// <summary>A passing decision with no refusal reason.</summary>
    /// <returns>The allowed decision.</returns>
    public static ContactDecision Ok() => new(true);
}

/// <summary>
/// The contact mechanism rules (TDS v3.0 section 6.6): format validation
/// per base type (overlay-added types carry their own schema), and the
/// primary constraint: at most one primary mechanism per type per party.
/// Duplicate detection on save and erasure previews are host-side flows
/// that consume the same records.
/// </summary>
public static class ContactMechanisms
{
    private static readonly Regex EmailPattern = new("^[^@\\s]+@[^@\\s]+\\.[^@\\s]+$", RegexOptions.Compiled);
    private static readonly Regex PhonePattern = new("^\\+?[0-9 .()/\\-]{5,}$", RegexOptions.Compiled);

    /// <summary>
    /// Validates the value format for a mechanism type: email and phone
    /// carry base patterns; address, social, postal-box and overlay-added
    /// types only require a non-blank value (their detailed formats live
    /// in the schema overlays).
    /// </summary>
    /// <param name="type">The mechanism type code.</param>
    /// <param name="value">The mechanism value.</param>
    /// <returns>The decision with a refusal reason, or the allowed decision.</returns>
    public static ContactDecision ValidateFormat(string type, string value)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (string.IsNullOrWhiteSpace(value))
        {
            return new ContactDecision(false, "the contact value must not be blank");
        }

        if (type == ContactMechanismTypes.Email && !EmailPattern.IsMatch(value))
        {
            return new ContactDecision(false, $"'{value}' is not a valid email address");
        }

        if (type == ContactMechanismTypes.Phone && !PhonePattern.IsMatch(value))
        {
            return new ContactDecision(false, $"'{value}' is not a valid phone number");
        }

        return ContactDecision.Ok();
    }

    /// <summary>
    /// Validates the primary constraint across one party's mechanisms: at
    /// most one primary per type per party.
    /// </summary>
    /// <param name="mechanisms">The party's contact mechanisms.</param>
    /// <returns>The decision naming the offending type, or the allowed decision.</returns>
    public static ContactDecision ValidatePrimaries(IEnumerable<ContactMechanism> mechanisms)
    {
        ArgumentNullException.ThrowIfNull(mechanisms);

        var offender = mechanisms
            .Where(m => m.IsPrimary)
            .GroupBy(m => m.Type, StringComparer.Ordinal)
            .FirstOrDefault(g => g.Count() > 1);

        return offender is null
            ? ContactDecision.Ok()
            : new ContactDecision(false,
                $"type '{offender.Key}' has {offender.Count()} primary mechanisms; only one primary per type per party is allowed");
    }
}
