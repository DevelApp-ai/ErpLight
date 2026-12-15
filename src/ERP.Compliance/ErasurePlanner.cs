namespace ERP.Compliance;

/// <summary>
/// The erasure action planned for one personal-data field (TDS v3.0
/// section 10.1: anonymize contact mechanisms, tombstone references, keep
/// legal-hold data).
/// </summary>
public enum ErasureAction
{
    /// <summary>Replace the value with an anonymized marker; the row stays for referential integrity (contact data).</summary>
    Anonymize,

    /// <summary>Tombstone the field: remove the value and keep a marker that erasure happened (identifiers and references).</summary>
    Tombstone,

    /// <summary>Hard delete of the field value (sensitive and special-category data with no referential role).</summary>
    Delete,

    /// <summary>Keep the data: a legal hold blocks erasure for this entity.</summary>
    Retain
}

/// <summary>One planned erasure step for a personal-data field.</summary>
/// <param name="Module">The module owning the entity.</param>
/// <param name="Entity">The entity holding the field.</param>
/// <param name="Path">The instance path of the field inside a record.</param>
/// <param name="Category">The GDPR category of the field.</param>
/// <param name="Action">The planned erasure action.</param>
/// <param name="Reason">Why the action was planned, recorded in the audit trail.</param>
public sealed record ErasureStep(
    string Module,
    string Entity,
    string Path,
    string Category,
    ErasureAction Action,
    string Reason);

/// <summary>Propagation planned for a secondary store holding copies of the subject's data.</summary>
/// <param name="Store">The secondary store, e.g. "outbox-history" or "backups".</param>
/// <param name="Action">The propagation action.</param>
/// <param name="Reason">Why the store needs attention.</param>
public sealed record SecondaryStoreStep(string Store, string Action, string Reason);

/// <summary>
/// The erasure plan for one data subject (TDS v3.0 section 10.1). Built
/// from the personal-data map; executed by the host's erasure drill.
/// </summary>
/// <param name="SubjectRef">The subject reference, e.g. the party id.</param>
/// <param name="TenantId">The tenant the plan was built for, or null.</param>
/// <param name="PlannedAtUtc">When the plan was built.</param>
/// <param name="Steps">The planned steps, one per personal-data field.</param>
/// <param name="SecondaryStores">The propagation steps for secondary stores.</param>
public sealed record ErasurePlan(
    string SubjectRef,
    Guid? TenantId,
    DateTimeOffset PlannedAtUtc,
    IReadOnlyList<ErasureStep> Steps,
    IReadOnlyList<SecondaryStoreStep> SecondaryStores)
{
    /// <summary>True when legal holds block every step: nothing to execute.</summary>
    public bool IsFullyBlocked =>
        Steps.Count > 0 && Steps.All(s => s.Action == ErasureAction.Retain);
}

/// <summary>
/// Builds erasure plans from personal-data maps (TDS v3.0 section 10.1).
/// Actions follow the section defaults: contact data is anonymized,
/// identifiers are tombstoned, sensitive and special-category data is
/// deleted; entities under legal hold are retained with the reason
/// recorded.
/// </summary>
public static class ErasurePlanner
{
    /// <summary>
    /// The secondary stores every erasure must reach (TDS v3.0 section
    /// 10.1: erasure requests must reach secondary stores too, the hard
    /// 80% of deletion architecture).
    /// </summary>
    public static readonly IReadOnlyList<SecondaryStoreStep> StandardSecondaryStores = new[]
    {
        new SecondaryStoreStep(
            "outbox-history",
            "propagate-subject-erased-event",
            "Outbox event payloads can carry the subject's data; the SubjectErasedEvent tells replicas and consumers to purge their copies."),
        new SecondaryStoreStep(
            "backups",
            "restore-window",
            "Backups keep the subject's data until they age out of the rotation; the restore runbook must re-check erasure requests after every restore.")
    };

    /// <summary>
    /// Builds the erasure plan for one subject from its personal-data map.
    /// </summary>
    /// <param name="subjectRef">The subject reference, e.g. the party id.</param>
    /// <param name="tenantId">The tenant the plan is built for, or null.</param>
    /// <param name="entries">The subject's personal-data entries.</param>
    /// <param name="isUnderLegalHold">Returns true when the (module, entity) is under legal hold.</param>
    /// <param name="plannedAtUtc">When the plan is built.</param>
    public static ErasurePlan Build(
        string subjectRef,
        Guid? tenantId,
        IReadOnlyList<PersonalDataEntry> entries,
        Func<string, string, bool> isUnderLegalHold,
        DateTimeOffset plannedAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subjectRef);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(isUnderLegalHold);

        var steps = new List<ErasureStep>();
        foreach (var group in entries.GroupBy(e => (e.Module, e.Entity)))
        {
            var held = isUnderLegalHold(group.Key.Module, group.Key.Entity);
            foreach (var entry in group)
            {
                if (held)
                {
                    steps.Add(new ErasureStep(
                        entry.Module, entry.Entity, entry.Path, entry.Category, ErasureAction.Retain,
                        "Legal hold on " + entry.Module + "/" + entry.Entity + " blocks erasure."));
                }
                else
                {
                    var action = ActionFor(entry.Category);
                    steps.Add(new ErasureStep(
                        entry.Module, entry.Entity, entry.Path, entry.Category, action, ReasonFor(action)));
                }
            }
        }

        return new ErasurePlan(subjectRef, tenantId, plannedAtUtc, steps, StandardSecondaryStores);
    }

    private static ErasureAction ActionFor(string category)
    {
        return category switch
        {
            "identifier" => ErasureAction.Tombstone,
            "contact" => ErasureAction.Anonymize,
            "sensitive" => ErasureAction.Delete,
            "special-category" => ErasureAction.Delete,
            // Defensive default: unknown categories cannot happen for
            // entries built by PersonalDataMapBuilder (categories are
            // validated), but a hand-built entry still plans safely.
            _ => ErasureAction.Tombstone
        };
    }

    private static string ReasonFor(ErasureAction action)
    {
        return action switch
        {
            ErasureAction.Anonymize => "Contact data is anonymized so the row stays but no longer reaches the subject.",
            ErasureAction.Tombstone => "Identifiers are tombstoned so references stay resolvable.",
            ErasureAction.Delete => "Sensitive and special-category data is deleted outright.",
            _ => "The data is retained."
        };
    }
}
