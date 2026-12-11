using System.Text.Json.Nodes;
using ERP.Host.Data;
using ERP.SchemaRegistry;

namespace ERP.Host.Services.SchemaRegistry;

/// <summary>
/// The host schema registry surface (TDS v3.0 section 4.3, milestone M15):
/// registering schema documents, pinning tenant activations, composing and
/// serving effective schemas, and validating write-path documents against
/// them. Cache invalidation runs both eagerly on writes and through the
/// schema.updated outbox event for other replicas.
/// </summary>
public interface ISchemaRegistryService
{
    /// <summary>
    /// Registers a schema document and publishes schema.updated for the
    /// entity. Only one version per (module, entity, layer) may be active;
    /// registering a new active version retires the previous one to
    /// Deprecated.
    /// </summary>
    /// <exception cref="InvalidOperationException">The version is already registered.</exception>
    /// <exception cref="FormatException">The version is not a valid schema version.</exception>
    Task<SchemaRegistryEntry> RegisterAsync(
        string module,
        string entity,
        SchemaLayer layer,
        string version,
        JsonObject schema,
        SchemaEntryStatus status = SchemaEntryStatus.Draft,
        CancellationToken cancellationToken = default);

    /// <summary>Gets one registry entry, or null when it is not registered.</summary>
    Task<SchemaRegistryEntry?> GetEntryAsync(
        string module,
        string entity,
        SchemaLayer layer,
        string version,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes the lifecycle status of one registry entry and publishes
    /// schema.updated. Activating a version retires the previously active
    /// version of the same (module, entity, layer) to Deprecated.
    /// </summary>
    /// <exception cref="InvalidOperationException">The entry is not registered.</exception>
    Task SetStatusAsync(
        string module,
        string entity,
        SchemaLayer layer,
        string version,
        SchemaEntryStatus status,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Upserts the tenant's activation (pinned overlay versions) and
    /// publishes schema.updated for the tenant. Refuses overlays that are
    /// not registered and active, and refuses activations whose composition
    /// would have refused merges (governance: fix the overlay or record a
    /// justified override in the overlay document first).
    /// </summary>
    /// <exception cref="InvalidOperationException">A pinned overlay is missing or not active.</exception>
    /// <exception cref="KeyNotFoundException">No active core schema exists for the entity.</exception>
    /// <exception cref="SchemaCompositionConflictException">The composed schema has refused merges.</exception>
    Task<SchemaActivation> ActivateAsync(
        Guid tenantId,
        string module,
        string entity,
        string? industryOverlayVersion,
        string? companyOverlayVersion,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the tenant's effective schema, composing it on a cache miss.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No active core schema exists for the entity.</exception>
    /// <exception cref="SchemaCompositionConflictException">The composed schema has refused merges.</exception>
    Task<EffectiveSchema> GetEffectiveSchemaAsync(
        Guid tenantId,
        string module,
        string entity,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates a write-path document against the tenant's effective
    /// schema. The write path asserts the "format" keyword (defense in
    /// depth, TDS v3.0 section 4.4); violations surface as issues with
    /// JSON-Pointer instance paths for the 422 body.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No active core schema exists for the entity.</exception>
    /// <exception cref="SchemaCompositionConflictException">The composed schema has refused merges.</exception>
    Task<ValidationOutcome> ValidateWriteAsync(
        Guid tenantId,
        string module,
        string entity,
        JsonNode document,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Drops cached effective schemas for the module (optionally one entity,
    /// one tenant); called eagerly after writes in this process.
    /// </summary>
    void InvalidateCache(string module, string? entity = null, Guid? tenantId = null);
}
