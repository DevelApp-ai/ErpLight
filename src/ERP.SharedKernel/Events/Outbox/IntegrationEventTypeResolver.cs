using System.Reflection;

namespace ERP.SharedKernel.Events.Outbox;

/// <summary>
/// Resolves the CLR type of a persisted integration event from its
/// <see cref="OutboxMessage.EventType"/> name so the dispatcher can
/// deserialize the JSON payload (TDS v2.0 §4.6, milestone M8).
/// </summary>
public interface IIntegrationEventTypeResolver
{
    /// <summary>
    /// Resolves the integration event type with the given name.
    /// </summary>
    /// <param name="eventType">The event type name.</param>
    /// <returns>The resolved type, or null when no loaded type matches.</returns>
    Type? Resolve(string eventType);
}

/// <summary>
/// Default resolver: scans loaded assemblies for concrete
/// <see cref="IntegrationEvent"/> subclasses and indexes them by name.
/// The map is rebuilt when a lookup misses, so plugin assemblies loaded
/// after the first resolve are found (the index is a cache, not a
/// registry).
/// </summary>
public sealed class AssemblyScanningIntegrationEventTypeResolver : IIntegrationEventTypeResolver
{
    private IReadOnlyDictionary<string, Type>? _typesByName;

    /// <inheritdoc />
    public Type? Resolve(string eventType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);

        if (_typesByName is not null && _typesByName.TryGetValue(eventType, out var cached))
        {
            return cached;
        }

        // Miss: rebuild (plugin assemblies may have been loaded since).
        _typesByName = BuildMap();

        return _typesByName.TryGetValue(eventType, out var type) ? type : null;
    }

    private static Dictionary<string, Type> BuildMap()
    {
        return AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(GetLoadableTypes)
            .Where(t => t is { IsAbstract: false, IsInterface: false }
                     && typeof(IntegrationEvent).IsAssignableFrom(t))
            .GroupBy(t => t.Name)
            .ToDictionary(g => g.Key, g => g.First());
    }

    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        // Some assemblies cannot emit all types (e.g. partially loaded
        // plugin contexts); resolve what is loadable and skip the rest.
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null)!;
        }
    }
}
