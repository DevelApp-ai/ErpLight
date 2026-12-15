using ERP.SharedKernel.Events;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// Outbox event (TDS v3.0 section 10.1, milestone M18): a data subject's
/// erasure drill completed. Outbox event payloads and every other
/// secondary store can carry the subject's data, so the erasure must
/// reach them too; consumers use the outbox event id to apply their
/// purge idempotently. The counts tell consumers whether the drill
/// executed steps or everything was under legal hold.
/// </summary>
public sealed class SubjectErasedEvent : IntegrationEvent
{
    /// <summary>The erased data subject (the party reference).</summary>
    public Guid PartyRef { get; init; }

    /// <summary>The tenant the subject belongs to, or null.</summary>
    public Guid? TenantId { get; init; }

    /// <summary>Who requested the erasure.</summary>
    public string RequestedBy { get; init; } = string.Empty;

    /// <summary>How many plan steps executed.</summary>
    public int ExecutedSteps { get; init; }

    /// <summary>How many plan steps a legal hold retained.</summary>
    public int RetainedSteps { get; init; }
}
