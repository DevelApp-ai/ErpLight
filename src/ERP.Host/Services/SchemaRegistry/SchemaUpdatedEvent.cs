using ERP.SharedKernel.Events;

namespace ERP.Host.Services.SchemaRegistry;

/// <summary>
/// Outbox event (TDS v3.0 section 4.3, milestone M15): a schema document or
/// tenant activation changed, so every cached effective schema for the
/// entity must be dropped. TenantId is null when the change affects every
/// tenant (a registry entry changed); set when only one tenant's activation
/// changed. Delivery through the outbox also covers other host replicas.
/// </summary>
public sealed class SchemaUpdatedEvent : IntegrationEvent
{
    /// <summary>The owning plugin module id of the changed schema.</summary>
    public string Module { get; init; } = string.Empty;

    /// <summary>The entity whose schema changed.</summary>
    public string Entity { get; init; } = string.Empty;

    /// <summary>The tenant whose activation changed, or null for all tenants.</summary>
    public Guid? TenantId { get; init; }
}
