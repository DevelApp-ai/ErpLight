namespace ERP.Host.Services.Workflows;

/// <summary>
/// Evidence pack entry (TDS v3.0 section 6.7, milestone M17): one recorded
/// step of an Elsa workflow instance. Entries are keyed by the workflow
/// instance id, so the pack shows the start-to-end trace of a tenant's
/// decision table review flow next to the Elsa execution journal.
/// </summary>
public sealed record WorkflowEvidenceEntry(
    string WorkflowInstanceId,
    string TenantId,
    string EventName,
    string Message,
    DateTimeOffset TimestampUtc);

/// <summary>
/// In-process collector behind the M17 execution-log evidence pack: the
/// RecordEvidence activity appends entries and the spike tests (plus any
/// demo host) read the pack to show what ran, for which tenant, and in
/// which order. Thread safe because outbox handlers run in concurrent
/// scopes. The spike keeps the pack in memory; persisting it is a rollout
/// item (docs/M17-Elsa-Spike-Report.md).
/// </summary>
public sealed class WorkflowEvidenceCollector
{
    private readonly object _gate = new();
    private readonly List<WorkflowEvidenceEntry> _entries = new();

    /// <summary>Appends one evidence entry.</summary>
    public void Record(WorkflowEvidenceEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (_gate)
        {
            _entries.Add(entry);
        }
    }

    /// <summary>Returns a point-in-time copy of the collected evidence.</summary>
    public IReadOnlyList<WorkflowEvidenceEntry> Snapshot()
    {
        lock (_gate)
        {
            return _entries.ToList();
        }
    }

    /// <summary>Clears the evidence pack; used for test isolation.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }
}
