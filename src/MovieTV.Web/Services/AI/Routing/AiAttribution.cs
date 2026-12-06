using MovieTV.Web.Models.AI;

namespace MovieTV.Web.Services.AI.Routing;

/// <summary>
/// Lets a provider whose identity varies per request (the router) tell <see cref="GuardedAIService"/> who really answered, so the
/// response is labelled with the true provider and Mock output is always labelled as Mock.
/// <para>
/// The guard opens a scope around each provider call; a provider reports into it. An AsyncLocal value set inside a called async method
/// does not flow back to the caller, so the scope holds a mutable result object that the callee fills in. Providers that never report
/// (the Mock, every existing provider) leave <see cref="Info"/> null and the guard keeps its fixed identity: behaviour is unchanged.
/// </para>
/// </summary>
public sealed class AiAttributionScope : IDisposable
{
    private static readonly AsyncLocal<AiAttributionScope?> Current = new();
    private readonly AiAttributionScope? _previous;

    private AiAttributionScope(AiAttributionScope? previous) => _previous = previous;

    /// <summary>The provider that reported itself for this call, or null when none did.</summary>
    public AiProviderInfo? Info { get; private set; }

    public static AiAttributionScope Begin()
    {
        var scope = new AiAttributionScope(Current.Value);
        Current.Value = scope;
        return scope;
    }

    /// <summary>Called by a routing provider. Ignored when there is no open scope or the identity is not a complete name and label.</summary>
    public static void Report(AiProviderInfo info)
    {
        if (info is null || string.IsNullOrWhiteSpace(info.Name) || string.IsNullOrWhiteSpace(info.Label)) return;
        var scope = Current.Value;
        if (scope is not null) scope.Info = info;
    }

    public void Dispose() => Current.Value = _previous;
}
