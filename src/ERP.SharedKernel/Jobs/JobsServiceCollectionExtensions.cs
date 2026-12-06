using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ERP.SharedKernel.Jobs;

/// <summary>
/// DI wiring for the timed-job substrate (TDS v2.0 §4.7, milestone M12).
/// The host registers <see cref="JobDbContext"/> itself
/// (provider-specific options, same connection as the application
/// database) and seeds <see cref="JobsOptions.Schedules"/> from
/// configuration, then calls <see cref="AddErpLightJobs"/>. Job executors
/// are plugin services (<see cref="IJobExecutor"/>) registered by their
/// module's ConfigureServices; resolution happens per dispatch cycle.
/// </summary>
public static class JobsServiceCollectionExtensions
{
    /// <summary>
    /// Registers the job ledger store and the
    /// <see cref="JobDispatcher"/> background service. The dispatcher is
    /// always registered but stays idle unless
    /// <see cref="JobsOptions.Enabled"/> is true, so local dev and test
    /// hosts can opt out.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Optional jobs tuning.</param>
    /// <returns>The service collection, for chaining.</returns>
    public static IServiceCollection AddErpLightJobs(
        this IServiceCollection services,
        Action<JobsOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions();
        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAdd(ServiceDescriptor.Singleton(typeof(TimeProvider), TimeProvider.System));
        services.TryAddScoped<IJobStore, EfJobStore>();

        // One dispatcher instance serves both registrations: the concrete
        // type (hosts and tests drive DispatchDueOnceAsync directly) and
        // the hosted service (the background polling loop).
        services.TryAddSingleton<JobDispatcher>();
        services.TryAddSingleton<IHostedService>(serviceProvider =>
            serviceProvider.GetRequiredService<JobDispatcher>());

        return services;
    }
}
