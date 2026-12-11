using ERP.SharedKernel.Events;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.SchemaRegistry;

/// <summary>
/// Drops cached effective schemas when the outbox delivers a
/// SchemaUpdatedEvent (TDS v3.0 section 4.3, milestone M15): writes in this
/// process drop eagerly, and this handler covers the outbox path and other
/// host replicas, where a registry or activation change made elsewhere must
/// not keep serving stale compositions.
/// </summary>
public sealed class SchemaCacheInvalidationHandler : IIntegrationEventHandler<SchemaUpdatedEvent>
{
    private readonly EffectiveSchemaCache _cache;
    private readonly ILogger<SchemaCacheInvalidationHandler> _logger;

    public SchemaCacheInvalidationHandler(
        EffectiveSchemaCache cache,
        ILogger<SchemaCacheInvalidationHandler> logger)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public Task HandleAsync(SchemaUpdatedEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var dropped = _cache.Invalidate(integrationEvent.Module, integrationEvent.Entity, integrationEvent.TenantId);
        if (dropped > 0)
        {
            _logger.LogInformation(
                "Schema registry: schema.updated dropped {Count} cached effective schema(s) for {Module}.{Entity}",
                dropped, integrationEvent.Module, integrationEvent.Entity);
        }

        return Task.CompletedTask;
    }
}
