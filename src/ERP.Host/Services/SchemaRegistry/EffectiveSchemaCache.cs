using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using ERP.SchemaRegistry;

namespace ERP.Host.Services.SchemaRegistry;

/// <summary>
/// One cached effective schema with its compiled validator.
/// </summary>
/// <param name="Effective">The composed effective schema and audit trail.</param>
/// <param name="Compiled">The compiled draft 2020-12 validator for the schema.</param>
public sealed record CachedEffectiveSchema(EffectiveSchema Effective, CompiledSchema Compiled);

/// <summary>
/// The in-memory effective-schema cache (TDS v3.0 section 4.3, milestone
/// M15): composed effective schemas and their compiled validators, keyed by
/// tenant, module, and entity. Entries are dropped eagerly on writes in the
/// same process and through the schema.updated outbox event for other
/// replicas. Registered as a singleton by design: it is the shared cache
/// across scopes.
/// </summary>
public sealed class EffectiveSchemaCache
{
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    private readonly record struct Entry(CachedEffectiveSchema Value, Guid TenantId, string Module, string Entity);

    /// <summary>The cache key for one tenant's entity.</summary>
    public static string KeyFor(Guid tenantId, string module, string entity)
        => $"{tenantId:N}:{module}:{entity}";

    /// <summary>Tries to get the cached effective schema for the key.</summary>
    public bool TryGet(string key, [MaybeNullWhen(false)] out CachedEffectiveSchema value)
    {
        if (_entries.TryGetValue(key, out var entry))
        {
            value = entry.Value;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>Stores a composed effective schema.</summary>
    public void Set(Guid tenantId, string module, string entity, CachedEffectiveSchema value)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(value);

        _entries[KeyFor(tenantId, module, entity)] = new Entry(value, tenantId, module, entity);
    }

    /// <summary>
    /// Drops the cached schemas matching the module, optionally narrowed to
    /// one entity and one tenant (null tenant: all tenants), and returns how
    /// many entries were dropped.
    /// </summary>
    public int Invalidate(string module, string? entity = null, Guid? tenantId = null)
    {
        ArgumentNullException.ThrowIfNull(module);

        var dropped = 0;
        foreach (var key in _entries.Keys)
        {
            if (!_entries.TryGetValue(key, out var entry))
            {
                continue;
            }

            if (!string.Equals(entry.Module, module, StringComparison.Ordinal))
            {
                continue;
            }

            if (entity is not null && !string.Equals(entry.Entity, entity, StringComparison.Ordinal))
            {
                continue;
            }

            if (tenantId is not null && entry.TenantId != tenantId)
            {
                continue;
            }

            if (_entries.TryRemove(key, out _))
            {
                dropped++;
            }
        }

        return dropped;
    }
}
