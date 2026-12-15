namespace ERP.Compliance;

/// <summary>
/// One retention policy row (TDS v3.0 sections 4.3 and 10.1): how long
/// records of a retention class are kept, and on what legal basis.
/// </summary>
/// <param name="RetentionClass">The retention class code carried by x-erplight.retention annotations.</param>
/// <param name="RetentionDays">The keep period in days; zero keeps the record for the day it was created.</param>
/// <param name="LegalBasis">The legal basis for the keep period, e.g. "legal-obligation" or "contract".</param>
/// <param name="Description">A human-readable description for the compliance export.</param>
public sealed record RetentionPolicy(
    string RetentionClass,
    int RetentionDays,
    string? LegalBasis,
    string? Description);

/// <summary>
/// The retention policy table (TDS v3.0 section 10.1): retention class
/// codes resolved to keep periods. The host stores the table as data and
/// resolves the class codes carried by schema annotations.
/// </summary>
public sealed class RetentionPolicyTable
{
    private readonly Dictionary<string, RetentionPolicy> _policies;

    public RetentionPolicyTable(IEnumerable<RetentionPolicy> policies)
    {
        ArgumentNullException.ThrowIfNull(policies);

        _policies = new Dictionary<string, RetentionPolicy>();
        foreach (var policy in policies)
        {
            if (policy.RetentionDays < 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(policies),
                    "The retention class '" + policy.RetentionClass + "' has a negative retention period.");
            }

            if (_policies.ContainsKey(policy.RetentionClass))
            {
                throw new ArgumentException(
                    "Duplicate retention class '" + policy.RetentionClass + "'.",
                    nameof(policies));
            }

            _policies[policy.RetentionClass] = policy;
        }
    }

    /// <summary>All policies in class-code order.</summary>
    public IReadOnlyList<RetentionPolicy> Policies =>
        _policies.Values.OrderBy(p => p.RetentionClass, StringComparer.Ordinal).ToList();

    /// <summary>Resolves a retention class code to its policy.</summary>
    /// <exception cref="KeyNotFoundException">The class is not in the table.</exception>
    public RetentionPolicy Resolve(string retentionClass)
    {
        if (!_policies.TryGetValue(retentionClass, out var policy))
        {
            throw new KeyNotFoundException("Unknown retention class '" + retentionClass + "'.");
        }

        return policy;
    }

    /// <summary>Tries to resolve a retention class code to its policy.</summary>
    public bool TryResolve(string retentionClass, out RetentionPolicy policy)
    {
        return _policies.TryGetValue(retentionClass, out policy!);
    }
}

/// <summary>
/// The retention state of one record (TDS v3.0 section 10.1: "every entity
/// row carries retention state"): the class that governs it, the keep
/// period and the date the record becomes due for deletion.
/// </summary>
/// <param name="RetentionClass">The governing retention class.</param>
/// <param name="RetentionDays">The keep period of that class.</param>
/// <param name="LegalBasis">The legal basis of the keep period.</param>
/// <param name="DueOn">The date the retention clock runs out: the record may be deleted from this day on.</param>
public sealed record RetentionEvaluation(
    string RetentionClass,
    int RetentionDays,
    string? LegalBasis,
    DateOnly DueOn)
{
    /// <summary>True on the due date and every day after it: the retention clock has run out.</summary>
    public bool IsPastRetention(DateOnly today) => DueOn <= today;
}

/// <summary>
/// Resolves retention classes and record dates into retention state (TDS
/// v3.0 section 10.1: retention classes resolved by policy tables).
/// </summary>
public static class RetentionClock
{
    /// <summary>
    /// Evaluates the retention state of a record from its retention class
    /// and its creation date.
    /// </summary>
    /// <exception cref="KeyNotFoundException">The retention class is not in the table.</exception>
    public static RetentionEvaluation Evaluate(
        RetentionPolicyTable table,
        string retentionClass,
        DateOnly createdOn)
    {
        ArgumentNullException.ThrowIfNull(table);

        var policy = table.Resolve(retentionClass);
        return new RetentionEvaluation(
            policy.RetentionClass,
            policy.RetentionDays,
            policy.LegalBasis,
            createdOn.AddDays(policy.RetentionDays));
    }
}
