using ERP.SharedKernel.Events;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// Outbox event (TDS v3.0 section 10.1, milestone M18): a GDPR erasure
/// drill completed for one data subject. Outbox event payloads can carry
/// the subject's data, so secondary stores must hear about erasures and
/// purge or crypto-shred their copies; the outbox event id makes the
/// delivery idempotent. Backups age out by rotation and re-check erasure
/// requests in the restore runbook (the restore-window plan step).
/// </summary>
public sealed class SubjectErasedEvent : IntegrationEvent
{
    /// <summary>The erased subject, a party reference.</summary>
    public Guid SubjectRef { get; init; }

    /// <summary>The tenant the drill ran for; null ran for shared surfaces.</summary>
    public Guid? TenantId { get; init; }
}
