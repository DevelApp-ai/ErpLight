using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ERP.Host.Data;
using ERP.SchemaRegistry;
using ERP.SharedKernel.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.SchemaRegistry;

/// <summary>
/// The host schema registry service (TDS v3.0 sections 4.3 and 4.4,
/// milestone M15): registry entries and tenant activations are persisted in
/// schema.registry / schema.activation, effective schemas are composed with
/// the most-restrictive-wins engine from the ERP.SchemaRegistry package,
/// cached in memory, and invalidated both eagerly on writes in this process
/// and across replicas through the schema.updated outbox event. Write-path
/// validation runs the draft 2020-12 pipeline with format assertion before
/// the transaction (violations map to 422 with JSON-Pointer paths).
/// </summary>
public class SchemaRegistryService : ISchemaRegistryService
{
    private readonly SchemaRegistryDbContext _database;
    private readonly IIntegrationEventBus _eventBus;
    private readonly EffectiveSchemaCache _cache;
    private readonly ILogger<SchemaRegistryService> _logger;

    public SchemaRegistryService(
        SchemaRegistryDbContext database,
        IIntegrationEventBus eventBus,
        EffectiveSchemaCache cache,
        ILogger<SchemaRegistryService> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<SchemaRegistryEntry> RegisterAsync(
        string module,
        string entity,
        SchemaLayer layer,
        string version,
        JsonObject schema,
        SchemaEntryStatus status = SchemaEntryStatus.Draft,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(schema);

        // The registry only accepts well-formed schema versions;
        // SchemaVersion.Parse throws FormatException for anything else.
        SchemaVersion.Parse(version);

        var existing = await _database.Registry.FirstOrDefaultAsync(
            e => e.Module == module && e.Entity == entity && e.Layer == layer && e.Version == version,
            cancellationToken);
        if (existing is not null)
        {
            throw new InvalidOperationException(
                $"Schema '{module}.{entity}' {layer} version {version} is already registered.");
        }

        var schemaJson = schema.ToJsonString();
        var entry = new SchemaRegistryEntry
        {
            Module = module,
            Entity = entity,
            Layer = layer,
            Version = version,
            SchemaJson = schemaJson,
            Status = status,
            Checksum = ChecksumOf(schemaJson),
            CreatedAtUtc = DateTime.UtcNow,
        };

        // One active version per (module, entity, layer): a registration that
        // enters as Active retires the previously active version.
        if (status == SchemaEntryStatus.Active)
        {
            await RetireOtherActiveVersionsAsync(entry, cancellationToken);
        }

        _database.Registry.Add(entry);
        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Schema registry: registered {Layer} schema {Module}.{Entity} v{Version} (status {Status})",
            layer, module, entity, version, status);
        InvalidateCache(module, entity);
        await PublishAsync(module, entity, tenantId: null, cancellationToken);
        return entry;
    }

    /// <inheritdoc />
    public async Task<SchemaRegistryEntry?> GetEntryAsync(
        string module,
        string entity,
        SchemaLayer layer,
        string version,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(version);

        return await _database.Registry.FirstOrDefaultAsync(
            e => e.Module == module && e.Entity == entity && e.Layer == layer && e.Version == version,
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task SetStatusAsync(
        string module,
        string entity,
        SchemaLayer layer,
        string version,
        SchemaEntryStatus status,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(version);

        var entry = await _database.Registry.FirstOrDefaultAsync(
            e => e.Module == module && e.Entity == entity && e.Layer == layer && e.Version == version,
            cancellationToken);
        if (entry is null)
        {
            throw new InvalidOperationException(
                $"Schema '{module}.{entity}' {layer} version {version} is not registered.");
        }

        entry.Status = status;
        if (status == SchemaEntryStatus.Active)
        {
            await RetireOtherActiveVersionsAsync(entry, cancellationToken);
        }

        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Schema registry: {Module}.{Entity} {Layer} v{Version} is now {Status}",
            module, entity, layer, version, status);
        InvalidateCache(module, entity);
        await PublishAsync(module, entity, tenantId: null, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<SchemaActivation> ActivateAsync(
        Guid tenantId,
        string module,
        string entity,
        string? industryOverlayVersion,
        string? companyOverlayVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(entity);

        // Governance: only registered, active overlays can be pinned, and the
        // composition must be free of refused merges; a refused activation
        // leaves no row behind.
        await RequireOverlayAsync(module, entity, SchemaLayer.Industry, industryOverlayVersion, cancellationToken);
        await RequireOverlayAsync(module, entity, SchemaLayer.Company, companyOverlayVersion, cancellationToken);

        var activation = await _database.Activations.FirstOrDefaultAsync(
            a => a.TenantId == tenantId && a.Module == module && a.Entity == entity,
            cancellationToken);
        if (activation is null)
        {
            activation = new SchemaActivation
            {
                TenantId = tenantId,
                Module = module,
                Entity = entity,
            };
            _database.Activations.Add(activation);
        }

        activation.IndustryOverlayVersion = industryOverlayVersion;
        activation.CompanyOverlayVersion = companyOverlayVersion;
        activation.UpdatedAtUtc = DateTime.UtcNow;

        // Compose with the pinned versions before saving: a conflict refusal
        // must not persist the activation row.
        var effective = await ComposeAsync(module, entity, activation, cancellationToken);
        if (!effective.IsValid)
        {
            throw new SchemaCompositionConflictException(effective.Conflicts);
        }

        await _database.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Schema registry: tenant {TenantId} activated {Module}.{Entity} (industry {Industry}, company {Company})",
            tenantId, module, entity, industryOverlayVersion ?? "-", companyOverlayVersion ?? "-");
        InvalidateCache(module, entity, tenantId);
        await PublishAsync(module, entity, tenantId, cancellationToken);
        return activation;
    }

    /// <inheritdoc />
    public async Task<EffectiveSchema> GetEffectiveSchemaAsync(
        Guid tenantId,
        string module,
        string entity,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(entity);

        return (await GetOrComposeAsync(tenantId, module, entity, cancellationToken)).Effective;
    }

    /// <inheritdoc />
    public async Task<ValidationOutcome> ValidateWriteAsync(
        Guid tenantId,
        string module,
        string entity,
        JsonNode document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        var cached = await GetOrComposeAsync(tenantId, module, entity, cancellationToken);

        // The write path asserts "format" (defense in depth, TDS v3.0 section
        // 4.4): violations surface as issues with JSON-Pointer paths.
        return cached.Compiled.Validate(document, requireFormatValidation: true);
    }

    /// <inheritdoc />
    public void InvalidateCache(string module, string? entity = null, Guid? tenantId = null)
    {
        ArgumentNullException.ThrowIfNull(module);

        var dropped = _cache.Invalidate(module, entity, tenantId);
        if (dropped > 0)
        {
            _logger.LogDebug(
                "Schema registry: dropped {Count} cached effective schema(s) for {Module}.{Entity}",
                dropped, module, entity ?? "*");
        }
    }

    private async Task<CachedEffectiveSchema> GetOrComposeAsync(
        Guid tenantId,
        string module,
        string entity,
        CancellationToken cancellationToken)
    {
        var key = EffectiveSchemaCache.KeyFor(tenantId, module, entity);
        if (_cache.TryGet(key, out var cached))
        {
            return cached;
        }

        var activation = await _database.Activations.FirstOrDefaultAsync(
            a => a.TenantId == tenantId && a.Module == module && a.Entity == entity,
            cancellationToken);
        var effective = await ComposeAsync(module, entity, activation, cancellationToken);
        if (!effective.IsValid)
        {
            throw new SchemaCompositionConflictException(effective.Conflicts);
        }

        var composed = new CachedEffectiveSchema(effective, SchemaValidator.Compile(effective));
        _cache.Set(tenantId, module, entity, composed);
        return composed;
    }

    private async Task<EffectiveSchema> ComposeAsync(
        string module,
        string entity,
        SchemaActivation? activation,
        CancellationToken cancellationToken)
    {
        // The core layer is mandatory and must be active; overlays apply in
        // layer order (TDS v3.0 section 12).
        var core = await _database.Registry
            .Where(e => e.Module == module && e.Entity == entity
                && e.Layer == SchemaLayer.Core && e.Status == SchemaEntryStatus.Active)
            .OrderByDescending(e => e.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (core is null)
        {
            throw new KeyNotFoundException($"No active core schema is registered for '{module}.{entity}'.");
        }

        var overlays = new List<OverlayDocument>();
        if (activation is not null)
        {
            if (activation.IndustryOverlayVersion is string industryVersion)
            {
                overlays.Add(await OverlayDocumentForAsync(module, entity, SchemaLayer.Industry, industryVersion, cancellationToken));
            }

            if (activation.CompanyOverlayVersion is string companyVersion)
            {
                overlays.Add(await OverlayDocumentForAsync(module, entity, SchemaLayer.Company, companyVersion, cancellationToken));
            }
        }

        return CompositionEngine.Compose(ParseSchema(core), overlays.ToArray());
    }

    private async Task<OverlayDocument> OverlayDocumentForAsync(
        string module,
        string entity,
        SchemaLayer layer,
        string version,
        CancellationToken cancellationToken)
    {
        var entry = await _database.Registry.FirstOrDefaultAsync(
            e => e.Module == module && e.Entity == entity && e.Layer == layer && e.Version == version,
            cancellationToken);
        if (entry is null)
        {
            throw new InvalidOperationException(
                $"Overlay '{module}.{entity}' {layer} version {version} is not registered.");
        }

        return new OverlayDocument(layer, $"{module}.{entity}", version, ParseSchema(entry));
    }

    private async Task RequireOverlayAsync(
        string module,
        string entity,
        SchemaLayer layer,
        string? version,
        CancellationToken cancellationToken)
    {
        if (version is null)
        {
            return;
        }

        var entry = await _database.Registry.FirstOrDefaultAsync(
            e => e.Module == module && e.Entity == entity && e.Layer == layer && e.Version == version,
            cancellationToken);
        if (entry is null)
        {
            throw new InvalidOperationException(
                $"Overlay '{module}.{entity}' {layer} version {version} is not registered.");
        }

        if (entry.Status != SchemaEntryStatus.Active)
        {
            throw new InvalidOperationException(
                $"Overlay '{module}.{entity}' {layer} version {version} is {entry.Status}; only active overlays can be pinned.");
        }
    }

    private async Task RetireOtherActiveVersionsAsync(SchemaRegistryEntry entry, CancellationToken cancellationToken)
    {
        var others = await _database.Registry
            .Where(e => e.Module == entry.Module && e.Entity == entry.Entity && e.Layer == entry.Layer
                && e.Id != entry.Id && e.Status == SchemaEntryStatus.Active)
            .ToListAsync(cancellationToken);
        foreach (var other in others)
        {
            other.Status = SchemaEntryStatus.Deprecated;
        }
    }

    private Task PublishAsync(string module, string entity, Guid? tenantId, CancellationToken cancellationToken)
        => _eventBus.PublishAsync(
            new SchemaUpdatedEvent
            {
                Module = module,
                Entity = entity,
                TenantId = tenantId,
                SourceModule = "ErpLight.Host",
            },
            cancellationToken);

    private static JsonObject ParseSchema(SchemaRegistryEntry entry)
    {
        if (JsonNode.Parse(entry.SchemaJson) is not JsonObject schema)
        {
            throw new InvalidOperationException(
                $"Schema '{entry.Module}.{entry.Entity}' {entry.Layer} version {entry.Version} is not a JSON object.");
        }

        return schema;
    }

    private static string ChecksumOf(string schemaJson)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(schemaJson)));
}
