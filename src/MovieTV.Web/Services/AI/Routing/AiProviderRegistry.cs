using System.Collections.Concurrent;

namespace MovieTV.Web.Services.AI.Routing;

/// <summary>
/// Every provider the application knows (<see cref="ProviderDescriptor"/>) and every adapter that is actually connected
/// (<see cref="ILlmClient"/>). There is no maximum: a new provider is one descriptor plus (when it uses a new wire protocol) one client,
/// and the router is unchanged. A descriptor without a client is shown in the dashboard as "not integrated", never as operational.
/// </summary>
public sealed class AiProviderRegistry
{
    private readonly ConcurrentDictionary<string, ProviderDescriptor> _descriptors = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ILlmClient> _clients = new(StringComparer.OrdinalIgnoreCase);

    public AiProviderRegistry() : this(ProviderCatalog.All) { }

    public AiProviderRegistry(IEnumerable<ProviderDescriptor> descriptors)
    {
        foreach (var d in descriptors) Add(d);
    }

    public void Add(ProviderDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var problem = ProviderCatalog.Validate(descriptor);
        if (problem is not null) throw new ArgumentException(problem, nameof(descriptor));
        if (!_descriptors.TryAdd(descriptor.Id, descriptor)) throw new ArgumentException($"Provider '{descriptor.Id}' is already registered.", nameof(descriptor));
    }

    /// <summary>Connects an adapter to a known provider. A client cannot be connected to a provider the catalog does not list.</summary>
    public void Connect(ILlmClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!_descriptors.TryGetValue(client.ProviderId, out var d)) throw new ArgumentException($"Unknown provider '{client.ProviderId}'.", nameof(client));
        if (d.BlockedReason is not null) throw new InvalidOperationException($"Provider '{d.Id}' is blocked and cannot be connected: {d.BlockedReason}");
        if (d.Pool == AiPool.None) throw new InvalidOperationException($"Provider '{d.Id}' is not in any pool and cannot be connected.");
        _clients[d.Id] = client;
    }

    public void Disconnect(string providerId) => _clients.TryRemove(providerId, out _);

    public IReadOnlyList<ProviderDescriptor> Descriptors => _descriptors.Values.OrderBy(d => d.Id, StringComparer.Ordinal).ToList();

    public bool TryGetDescriptor(string id, out ProviderDescriptor descriptor) => _descriptors.TryGetValue(id, out descriptor!);

    public bool TryGetClient(string id, out ILlmClient client) => _clients.TryGetValue(id, out client!);

    public bool IsConnected(string id) => _clients.ContainsKey(id);
}
