using System.Reflection;
using ERP.Host.Services;

namespace ERP.Host.Services.Knowledge;

/// <summary>
/// The plugin surface the host binds to at runtime (TDS v3.0 section
/// 9.3, milestone M24 part 4): the Knowledge Activation plugin's
/// answer service, its synthesis interface, its request record and the
/// answer method. The host project carries no plugin reference, so
/// these types are resolved by reflection from the loaded plugin's
/// assembly; tests substitute their own assembly through the resolver.
/// </summary>
/// <param name="AnswerServiceType">The plugin's KnowledgeAnswerService (concrete, registered by the plugin in the host container).</param>
/// <param name="SynthesisInterfaceType">The plugin's IAnswerSynthesisProvider interface.</param>
/// <param name="AnswerRequestType">The plugin's KnowledgeAnswerRequest record.</param>
/// <param name="AnswerMethod">The plugin's AnswerAsync(question, maxChunks, cancellationToken) method.</param>
public sealed record KnowledgePluginTypes(
    Type AnswerServiceType,
    Type SynthesisInterfaceType,
    Type AnswerRequestType,
    MethodInfo AnswerMethod)
{
    /// <summary>The full name of the plugin's answer service.</summary>
    public const string AnswerServiceTypeName = "ERP.Plugin.KnowledgeActivation.Answers.KnowledgeAnswerService";

    /// <summary>The full name of the plugin's synthesis interface.</summary>
    public const string SynthesisInterfaceTypeName = "ERP.Plugin.KnowledgeActivation.Answers.IAnswerSynthesisProvider";

    /// <summary>The full name of the plugin's synthesis request record.</summary>
    public const string AnswerRequestTypeName = "ERP.Plugin.KnowledgeActivation.Answers.KnowledgeAnswerRequest";

    /// <summary>
    /// Resolves the plugin surface from one assembly; a missing or
    /// drifted type is a hard failure, never a silent default.
    /// </summary>
    public static KnowledgePluginTypes FromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var answerServiceType = assembly.GetType(AnswerServiceTypeName, throwOnError: false)
            ?? throw new InvalidOperationException(
                $"The Knowledge Activation plugin surface drifted: '{AnswerServiceTypeName}' was not found.");
        var synthesisInterfaceType = assembly.GetType(SynthesisInterfaceTypeName, throwOnError: false)
            ?? throw new InvalidOperationException(
                $"The Knowledge Activation plugin surface drifted: '{SynthesisInterfaceTypeName}' was not found.");
        var answerRequestType = assembly.GetType(AnswerRequestTypeName, throwOnError: false)
            ?? throw new InvalidOperationException(
                $"The Knowledge Activation plugin surface drifted: '{AnswerRequestTypeName}' was not found.");
        var answerMethod = answerServiceType.GetMethod(
            "AnswerAsync",
            BindingFlags.Public | BindingFlags.Instance,
            binder: null,
            new[] { typeof(string), typeof(int), typeof(CancellationToken) },
            modifiers: null)
            ?? throw new InvalidOperationException(
                "The Knowledge Activation plugin surface drifted: 'AnswerAsync(string, int, CancellationToken)' was not found.");

        return new KnowledgePluginTypes(
            answerServiceType,
            synthesisInterfaceType,
            answerRequestType,
            answerMethod);
    }
}

/// <summary>
/// Resolves the Knowledge Activation plugin surface for the host
/// wiring. Injectable so tests substitute their own "fake plugin"
/// assembly instead of loading the real plugin.
/// </summary>
public interface IKnowledgePluginTypeResolver
{
    /// <summary>
    /// The plugin types, or null when the Knowledge Activation plugin is
    /// not loaded; callers fail closed on null.
    /// </summary>
    KnowledgePluginTypes? Resolve();
}

/// <summary>
/// The default resolver: the loaded Knowledge Activation plugin's
/// assembly. The host wires the knowledge surface only after the
/// plugin discovery completed, so the resolver reads the plugin
/// manager's loaded modules.
/// </summary>
public sealed class LoadedKnowledgePluginTypeResolver : IKnowledgePluginTypeResolver
{
    /// <summary>The Knowledge Activation plugin's module id.</summary>
    public const string ModuleId = "KnowledgeActivation";

    private readonly PluginManager _plugins;

    public LoadedKnowledgePluginTypeResolver(PluginManager plugins)
    {
        _plugins = plugins ?? throw new ArgumentNullException(nameof(plugins));
    }

    /// <inheritdoc />
    public KnowledgePluginTypes? Resolve()
    {
        var plugin = _plugins.LoadedPlugins.FirstOrDefault(loaded =>
            string.Equals(loaded.ModuleId, ModuleId, StringComparison.Ordinal));
        if (plugin is null)
        {
            return null;
        }

        try
        {
            return KnowledgePluginTypes.FromAssembly(plugin.GetType().Assembly);
        }
        catch (InvalidOperationException)
        {
            // The plugin is loaded but its answer surface drifted; the
            // surface counts as unavailable and the caller fails closed.
            return null;
        }
    }
}

/// <summary>
/// Reflection helpers of the knowledge bridge (TDS v3.0 section 9.3,
/// milestone M24 part 4): property reads by name with hard failures on
/// a drifted contract (missing or wrongly typed properties), never
/// silent defaults.
/// </summary>
internal static class KnowledgeReflection
{
    internal static string RequireString(object instance, string propertyName)
    {
        return ReadProperty(instance, propertyName) is string value
            ? value
            : throw Drifted(instance, propertyName, "a string");
    }

    internal static bool RequireBool(object instance, string propertyName)
    {
        return ReadProperty(instance, propertyName) is bool value
            ? value
            : throw Drifted(instance, propertyName, "a boolean");
    }

    internal static float RequireFloat(object instance, string propertyName)
    {
        return ReadProperty(instance, propertyName) is float value
            ? value
            : throw Drifted(instance, propertyName, "a float");
    }

    internal static int RequireInt(object instance, string propertyName)
    {
        return ReadProperty(instance, propertyName) is int value
            ? value
            : throw Drifted(instance, propertyName, "an int");
    }

    internal static Guid RequireGuid(object instance, string propertyName)
    {
        return ReadProperty(instance, propertyName) is Guid value
            ? value
            : throw Drifted(instance, propertyName, "a Guid");
    }

    internal static IReadOnlyList<string> ReadStrings(object instance, string propertyName)
    {
        return ReadProperty(instance, propertyName) is IEnumerable<string> values
            ? values.ToList()
            : throw Drifted(instance, propertyName, "a string collection");
    }

    internal static IReadOnlyList<object> ReadCollection(object instance, string propertyName)
    {
        return ReadProperty(instance, propertyName) is System.Collections.IEnumerable values
            ? values.Cast<object>().ToList()
            : throw Drifted(instance, propertyName, "a collection");
    }

    internal static object? ReadProperty(object instance, string propertyName)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return instance.GetType().GetProperty(propertyName)?.GetValue(instance);
    }

    private static InvalidOperationException Drifted(object instance, string propertyName, string expected)
        => new(
            $"The Knowledge Activation plugin surface drifted: '{instance.GetType().Name}.{propertyName}' is no longer {expected}.");
}
