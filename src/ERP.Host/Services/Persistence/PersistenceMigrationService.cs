using ERP.Host.Data;
using ERP.SharedKernel.Contracts;
using ERP.SharedKernel.Events.Outbox;
using ERP.SharedKernel.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Persistence;

/// <summary>
/// Startup database migration service (TDS v2.0 §4.3, milestone M4).
/// PostgreSQL is the org-standard database (PluginJobRunner #29). Each plugin
/// that implements <see cref="IDataModule"/> owns one schema; migrations run
/// inside a transaction guarded by a PostgreSQL transaction-level advisory
/// lock so concurrent host replicas cannot apply the same migration twice.
/// Contexts without migrations fall back to EnsureCreated. Any failure is
/// fail-fast: the host must not start against a half-migrated database.
/// </summary>
public class PersistenceMigrationService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<PersistenceMigrationService> _logger;

    public PersistenceMigrationService(
        IServiceProvider serviceProvider,
        ILogger<PersistenceMigrationService> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    /// <summary>
    /// Migrates the host's own <see cref="ApplicationDbContext"/>, the
    /// outbox context (TDS v2.0 §4.6, milestone M8), the job ledger
    /// context (TDS v2.0 §4.7, milestone M12), the schema registry context
    /// (TDS v3.0 §4.3, milestone M15), the modeling primitives context
    /// (TDS v3.0 §6, milestone M16), the compliance pack context (TDS v3.0 section 10, milestone M18) and the DbContext of every
    /// loaded plugin that implements <see cref="IDataModule"/>.
    /// </summary>
    public async Task MigrateAllAsync(IReadOnlyList<IPluginModule> plugins, CancellationToken cancellationToken = default)
    {
        var hostContext = _serviceProvider.GetRequiredService<ApplicationDbContext>();
        _logger.LogInformation("Persistence: migrating host ApplicationDbContext");
        await MigrateAsync(hostContext, cancellationToken);

        // Outbox (TDS v2.0 §4.6, milestone M8): the integration-event outbox
        // lives in its own schema in the same database and follows the same
        // startup rules as the host and plugin contexts.
        var outboxContext = _serviceProvider.GetRequiredService<OutboxDbContext>();
        _logger.LogInformation("Persistence: migrating outbox OutboxDbContext");
        await MigrateAsync(outboxContext, cancellationToken);

        // Job ledger (TDS v2.0 §4.7, milestone M12): the PJR-pattern job
        // rows live in their own schema in the same database.
        var jobContext = _serviceProvider.GetRequiredService<JobDbContext>();
        _logger.LogInformation("Persistence: migrating job ledger JobDbContext");
        await MigrateAsync(jobContext, cancellationToken);

        // Schema registry (TDS v3.0 §4.3, milestone M15): the registry and
        // activation rows live in their own schema in the same database.
        var schemaRegistryContext = _serviceProvider.GetRequiredService<SchemaRegistryDbContext>();
        _logger.LogInformation("Persistence: migrating schema registry SchemaRegistryDbContext");
        await MigrateAsync(schemaRegistryContext, cancellationToken);

        // Modeling primitives (TDS v3.0 section 6, milestone M16): the
        // taxonomy, party, status, ownership and legal tables live in
        // their own schemas in the same database.
        var modelingContext = _serviceProvider.GetRequiredService<ModelingDbContext>();
        _logger.LogInformation("Persistence: migrating modeling ModelingDbContext");
        await MigrateAsync(modelingContext, cancellationToken);

        // Compliance pack (TDS v3.0 section 10, milestone M18): the
        // retention policies, legal holds, erasure records and audit
        // entries live in their own schema in the same database.
        var complianceContext = _serviceProvider.GetRequiredService<ComplianceDbContext>();
        _logger.LogInformation("Persistence: migrating compliance ComplianceDbContext");
        await MigrateAsync(complianceContext, cancellationToken);

        foreach (var plugin in plugins.Where(p => p is IDataModule))
        {
            var dataModule = (IDataModule)plugin;
            var context = (DbContext)_serviceProvider.GetRequiredService(dataModule.DbContextType);
            _logger.LogInformation("Persistence: plugin {ModuleId} provides data module (schema '{Schema}')",
                plugin.ModuleId, dataModule.Schema);
            await MigrateAsync(context, cancellationToken);
        }
    }

    /// <summary>
    /// Migrates a single context. Relational providers with a migrations
    /// assembly use <see cref="RelationalDatabaseFacadeExtensions.MigrateAsync"/>
    /// under a transaction-level advisory lock; everything else uses
    /// <see cref="DatabaseFacade.EnsureCreatedAsync"/>.
    /// </summary>
    public async Task MigrateAsync(DbContext context, CancellationToken cancellationToken = default)
    {
        var database = context.Database;
        if (!database.IsRelational() || !HasMigrations(context))
        {
            _logger.LogInformation("Persistence: {Context} has no migrations, using EnsureCreated",
                context.GetType().Name);
            await database.EnsureCreatedAsync(cancellationToken);
            return;
        }

        var lockName = GetLockName(context);
        _logger.LogInformation("Persistence: acquiring advisory lock '{LockName}' for {Context}",
            lockName, context.GetType().Name);

        var strategy = database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await database.BeginTransactionAsync(cancellationToken);
            await database.GetDbConnection().OpenAsync(cancellationToken);
            await using (var command = database.GetDbConnection().CreateCommand())
            {
                command.CommandText = $"SELECT pg_advisory_xact_lock(hashtext('{lockName}'))";
                command.Transaction = transaction.GetDbTransaction();
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await database.MigrateAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
        _logger.LogInformation("Persistence: {Context} migrated", context.GetType().Name);
    }

    /// <summary>
    /// Deterministic advisory-lock name for a context type, stable across
    /// replicas so they serialize on the same lock.
    /// </summary>
    public static string GetLockName(DbContext context)
        => $"erplight-migrations:{context.GetType().FullName}";

    /// <summary>
    /// True when the context uses a relational provider and its assembly
    /// (or the configured migrations assembly) contains EF Core migrations.
    /// </summary>
    public static bool HasMigrations(DbContext context)
    {
        if (!context.Database.IsRelational())
        {
            return false;
        }

        var migrationsAssembly = context.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrationsAssembly>();
        return migrationsAssembly.Migrations.Count > 0;
    }
}
