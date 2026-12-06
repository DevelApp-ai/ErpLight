using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ERP.SharedKernel.Events.Outbox;

/// <summary>
/// DI wiring for the outbox event bus (TDS v2.0 §4.6, milestones M8/M12).
/// The host registers <see cref="OutboxDbContext"/> itself
/// (provider-specific options, same connection as the application
/// database), then calls <see cref="AddErpLightOutbox"/>. The dispatcher is
/// always registered but stays idle unless
/// <see cref="OutboxOptions.AutoDispatch"/> is true, so local dev and test
/// hosts can opt out. From milestone M12 this also registers the unified
/// <see cref="IEventBus"/> facade over the in-process and outbox legs;
/// external adapters (<see cref="IOutboxExternalPublisher"/>) are
/// registered by the host (Postmaster transport) and resolved by the
/// dispatcher per cycle.
/// </summary>
public static class OutboxServiceCollectionExtensions
{
    /// <summary>
    /// Registers the outbox event bus: <see cref="IIntegrationEventBus"/>,
    /// <see cref="IOutboxStore"/>, the integration event type resolver, the
    /// <see cref="OutboxDispatcher"/> background service and the
    /// <see cref="IEventBus"/> facade.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Optional outbox tuning.</param>
    /// <returns>The service collection, for chaining.</returns>
    public static IServiceCollection AddErpLightOutbox(
        this IServiceCollection services,
        Action<OutboxOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions();
        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAdd(ServiceDescriptor.Singleton(typeof(TimeProvider), TimeProvider.System));
        services.TryAddSingleton<IIntegrationEventTypeResolver, AssemblyScanningIntegrationEventTypeResolver>();
        services.TryAddScoped<IOutboxStore, EfOutboxStore>();
        services.TryAddScoped<IIntegrationEventBus, OutboxEventBus>();
        services.TryAddScoped<IEventBus, EventBus>();

        // One dispatcher instance serves both registrations: the concrete
        // type (hosts and tests drive DispatchDueOnceAsync directly) and
        // the hosted service (the background polling loop).
        services.TryAddSingleton<OutboxDispatcher>();
        services.TryAddSingleton<IHostedService>(serviceProvider =>
            serviceProvider.GetRequiredService<OutboxDispatcher>());

        return services;
    }
}
