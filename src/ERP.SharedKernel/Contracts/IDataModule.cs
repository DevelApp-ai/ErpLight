namespace ERP.SharedKernel.Contracts;

/// <summary>
/// Optional contract a plugin module can implement to declare that it owns a
/// database schema and an Entity Framework Core <see cref="DbContext"/> type
/// (TDS v2.0 §4.3, milestone M4). The host's PersistenceMigrationService uses
/// this to run migrations for plugin schemas at startup, one PostgreSQL schema
/// per plugin, isolated by a transaction-level advisory lock.
/// </summary>
public interface IDataModule
{
    /// <summary>
    /// Gets the PostgreSQL schema owned by this plugin (e.g., "finance").
    /// </summary>
    string Schema { get; }

    /// <summary>
    /// Gets the <see cref="DbContext"/> type that maps this plugin's schema.
    /// The host resolves an instance of this type from DI during startup
    /// migration.
    /// </summary>
    Type DbContextType { get; }

    /// <summary>
    /// Gets the assembly that contains the EF Core migrations for
    /// <see cref="DbContextType"/>, or null when the plugin ships without
    /// migrations (the host then falls back to EnsureCreated).
    /// </summary>
    string? MigrationsAssembly { get; }
}
