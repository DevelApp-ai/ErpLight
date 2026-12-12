using System.Text.Json.Nodes;

namespace ERP.ModelingPrimitives;

/// <summary>
/// A relationship type registry entry (TDS v3.0 section 6.3): types are
/// registry data, a typed taxonomy (supplier-of, partner-of, subsidiary-of,
/// treats, refers-to), never enums in code.
/// </summary>
/// <param name="Code">The type code.</param>
/// <param name="InverseCode">The declared inverse for asymmetric types (parent-of -> child-of); null means symmetric (partner-of).</param>
/// <param name="MaxCardinality">How many relationships of this type one party may hold; null means unlimited.</param>
public sealed record RelationshipType(string Code, string? InverseCode = null, int? MaxCardinality = null);

/// <summary>
/// A peer-to-peer relationship between parties (TDS v3.0 section 6.3).
/// Temporal validity is mandatory; party references stay logical Guids per
/// the repo convention (no cross-plugin foreign keys).
/// </summary>
/// <param name="FromPartyRef">The source party.</param>
/// <param name="ToPartyRef">The target party.</param>
/// <param name="TypeCode">The relationship type code from the registry.</param>
/// <param name="ValidFrom">The day the relationship takes effect.</param>
/// <param name="ValidTo">The last day of effect; null means open-ended.</param>
/// <param name="Attributes">Type-specific attributes.</param>
public sealed record Relationship(
    Guid FromPartyRef,
    Guid ToPartyRef,
    string TypeCode,
    DateOnly ValidFrom,
    DateOnly? ValidTo = null,
    JsonObject? Attributes = null)
{
    /// <summary>Returns true when the relationship is in effect on the given day.</summary>
    /// <param name="date">The day to test.</param>
    /// <returns>True when the day falls inside the validity period.</returns>
    public bool IsEffectiveOn(DateOnly date)
    {
        return date >= ValidFrom && (ValidTo is null || date <= ValidTo.Value);
    }
}

/// <summary>The outcome of a relationship rule check.</summary>
/// <param name="Allowed">True when the operation passes the relationship rules.</param>
/// <param name="Reason">Human-readable refusal reason; null when allowed.</param>
public sealed record RelationshipDecision(bool Allowed, string? Reason = null)
{
    /// <summary>A passing decision with no refusal reason.</summary>
    /// <returns>The allowed decision.</returns>
    public static RelationshipDecision Ok() => new(true);
}

/// <summary>
/// The relationship engine (TDS v3.0 section 6.3): party self-reference,
/// temporal validity, overlap detection for the storage-layer exclusion
/// constraint (no overlapping duplicates per type), and the cardinality
/// rules declared in the type registry. Asymmetric types expose their
/// implicit inverse so traversals read correctly in both directions.
/// </summary>
public static class Relationships
{
    /// <summary>Refuses a party relating to itself.</summary>
    /// <param name="relationship">The candidate relationship.</param>
    /// <returns>The decision with a refusal reason, or the allowed decision.</returns>
    public static RelationshipDecision ValidateParties(Relationship relationship)
    {
        ArgumentNullException.ThrowIfNull(relationship);

        return relationship.FromPartyRef == relationship.ToPartyRef
            ? new RelationshipDecision(false, "a party cannot relate to itself")
            : RelationshipDecision.Ok();
    }

    /// <summary>Refuses validity periods that end before they start; open-ended is legal.</summary>
    /// <param name="validFrom">The first effective day.</param>
    /// <param name="validTo">The last effective day, null for open-ended.</param>
    /// <returns>The decision with a refusal reason, or the allowed decision.</returns>
    public static RelationshipDecision ValidatePeriod(DateOnly validFrom, DateOnly? validTo)
    {
        return validTo is not null && validTo.Value < validFrom
            ? new RelationshipDecision(false, "the validity period ends before it starts")
            : RelationshipDecision.Ok();
    }

    /// <summary>Validates the party pair and the validity period of a candidate relationship.</summary>
    /// <param name="relationship">The candidate relationship.</param>
    /// <returns>The first violated rule's decision, or the allowed decision.</returns>
    public static RelationshipDecision Validate(Relationship relationship)
    {
        var parties = ValidateParties(relationship);
        if (!parties.Allowed)
        {
            return parties;
        }

        return ValidatePeriod(relationship.ValidFrom, relationship.ValidTo);
    }

    /// <summary>
    /// Tests two validity periods for overlap, bounds inclusive, null end
    /// treated as open-ended. The host uses this to refuse overlapping
    /// duplicates per type before save; the storage layer enforces the
    /// same rule with an exclusion constraint.
    /// </summary>
    /// <param name="fromA">The first period's start.</param>
    /// <param name="toA">The first period's end, null for open-ended.</param>
    /// <param name="fromB">The second period's start.</param>
    /// <param name="toB">The second period's end, null for open-ended.</param>
    /// <returns>True when the periods share at least one day.</returns>
    public static bool Overlaps(DateOnly fromA, DateOnly? toA, DateOnly fromB, DateOnly? toB)
    {
        return fromA <= (toB ?? DateOnly.MaxValue) && fromB <= (toA ?? DateOnly.MaxValue);
    }

    /// <summary>
    /// Validates the cardinality rule from the type registry: a party may
    /// not hold more relationships of the type than the declared maximum.
    /// </summary>
    /// <param name="type">The relationship type registry entry.</param>
    /// <param name="currentCount">How many relationships of the type the party already holds.</param>
    /// <returns>The decision with a refusal reason, or the allowed decision.</returns>
    public static RelationshipDecision ValidateCardinality(RelationshipType type, int currentCount)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentOutOfRangeException.ThrowIfNegative(currentCount);

        return type.MaxCardinality is int max && currentCount >= max
            ? new RelationshipDecision(false,
                $"the party already holds {currentCount} relationship(s) of type '{type.Code}', the declared maximum")
            : RelationshipDecision.Ok();
    }

    /// <summary>
    /// The implicit inverse of a type: asymmetric types declare their
    /// inverse in the registry (parent-of -> child-of); symmetric types
    /// read the same in both directions.
    /// </summary>
    /// <param name="type">The relationship type registry entry.</param>
    /// <returns>The inverse type code.</returns>
    public static string InverseOf(RelationshipType type)
    {
        ArgumentNullException.ThrowIfNull(type);

        return type.InverseCode ?? type.Code;
    }
}
