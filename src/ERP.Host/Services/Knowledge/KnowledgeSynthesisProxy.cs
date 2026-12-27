using System.Reflection;

namespace ERP.Host.Services.Knowledge;

/// <summary>
/// The DispatchProxy bridge of the knowledge synthesis overlay (TDS
/// v3.0 section 9.3, milestone M24 part 4): the host cannot compile
/// against the plugin's IAnswerSynthesisProvider (the host project
/// carries no plugin reference), so this proxy implements that
/// interface at runtime and forwards SynthesizeAsync to the
/// host-owned IHostAnswerSynthesis implementation (Mistral or local
/// OpenAI-compatible), mapping the request by reflection. The bridge
/// returns the inner task directly, so the async state machine
/// completes on the host implementation. Anything else crossing the
/// bridge is a hard failure, never a silent pass-through. The class
/// must stay unsealed: DispatchProxy generates a runtime subclass of
/// it.
/// </summary>
public class KnowledgeSynthesisProxy : DispatchProxy
{
    private IHostAnswerSynthesis _inner = null!;

    /// <summary>
    /// Creates one proxy instance implementing the plugin's synthesis
    /// interface that forwards to the host implementation.
    /// </summary>
    /// <param name="synthesisInterfaceType">The plugin's IAnswerSynthesisProvider interface type.</param>
    /// <param name="inner">The host-owned synthesis implementation.</param>
    public static object Create(Type synthesisInterfaceType, IHostAnswerSynthesis inner)
    {
        ArgumentNullException.ThrowIfNull(synthesisInterfaceType);
        ArgumentNullException.ThrowIfNull(inner);

        if (!synthesisInterfaceType.IsInterface)
        {
            throw new ArgumentException(
                "The knowledge synthesis bridge implements an interface; the plugin type is not one.",
                nameof(synthesisInterfaceType));
        }

        var proxy = (KnowledgeSynthesisProxy)DispatchProxy.Create(synthesisInterfaceType, typeof(KnowledgeSynthesisProxy));
        proxy._inner = inner;
        return proxy;
    }

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null
            || !string.Equals(targetMethod.Name, "SynthesizeAsync", StringComparison.Ordinal)
            || args is null
            || args.Length < 1
            || args[0] is null)
        {
            throw new InvalidOperationException(
                "The knowledge synthesis bridge only carries SynthesizeAsync(request, cancellationToken) calls.");
        }

        // The request is the plugin's KnowledgeAnswerRequest record:
        // Question, ContextChunks and Citations map by name.
        var request = args[0];
        var prompt = new KnowledgeSynthesisPrompt(
            KnowledgeReflection.RequireString(request, "Question"),
            KnowledgeReflection.ReadStrings(request, "ContextChunks"),
            KnowledgeReflection.ReadStrings(request, "Citations"));

        var cancellationToken = args.Length >= 2 && args[1] is CancellationToken token
            ? token
            : CancellationToken.None;

        // The interface method returns Task<string>; DispatchProxy hands
        // the returned object straight back to the caller, so returning
        // the inner task completes the call on the host implementation.
        return _inner.SynthesizeAsync(prompt, cancellationToken);
    }
}
