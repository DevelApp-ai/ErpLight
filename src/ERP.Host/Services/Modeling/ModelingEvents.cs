using ERP.SharedKernel.Events;

namespace ERP.Host.Services.Modeling;

/// <summary>
/// Outbox event (TDS v3.0 section 6.5, milestone M16): a status transition
/// with the declared side effects was applied. One event carries one effect
/// key, so consumers subscribe per key and the outbox event id makes the
/// delivery idempotent.
/// </summary>
public sealed class StatusSideEffectEvent : IntegrationEvent
{
    /// <summary>The owning plugin module id of the transitioned record.</summary>
    public string Module { get; init; } = string.Empty;

    /// <summary>The entity whose record transitioned.</summary>
    public string Entity { get; init; } = string.Empty;

    /// <summary>The record that transitioned (a logical cross-schema reference).</summary>
    public Guid RecordId { get; init; }

    /// <summary>The side-effect event key declared by the transition, e.g. "notify-carrier".</summary>
    public string EffectKey { get; init; } = string.Empty;
}

/// <summary>
/// Outbox event (TDS v3.0 section 6.8, milestone M16): a source-of-truth
/// field changed and the propagation plan names one derived copy to
/// update. One event carries one target. Consumers apply the copy keyed
/// on the outbox event id, so a redelivered event is a no-op; named
/// transforms are applied consumer-side before the write.
/// </summary>
public sealed class FieldPropagationPlannedEvent : IntegrationEvent
{
    /// <summary>The changed owning field, e.g. "party.legalName".</summary>
    public string SourcePath { get; init; } = string.Empty;

    /// <summary>The source's new value; null means cleared.</summary>
    public string? SourceValue { get; init; }

    /// <summary>The derived copy to update.</summary>
    public string TargetPath { get; init; } = string.Empty;

    /// <summary>The named transform to apply before the copy; null means identity.</summary>
    public string? Transform { get; init; }
}

/// <summary>
/// Outbox event (TDS v3.0 section 6.7, milestone M17): a decision table
/// version was registered (re-registering the same slot replaces it).
/// Consumers invalidate cached table definitions; the outbox event id
/// makes the delivery idempotent.
/// </summary>
public sealed class DecisionTableUpdatedEvent : IntegrationEvent
{
    /// <summary>The registered table code.</summary>
    public string Code { get; init; } = string.Empty;

    /// <summary>The registered registry version.</summary>
    public int Version { get; init; }

    /// <summary>The tenant the version belongs to; null means the shared base table.</summary>
    public Guid? TenantId { get; init; }

    /// <summary>True when the registered version is published and therefore active.</summary>
    public bool IsPublished { get; init; }
}
