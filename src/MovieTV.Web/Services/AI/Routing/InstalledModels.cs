namespace MovieTV.Web.Services.AI.Routing;

/// <summary>A client whose server can say which models are installed (local inference only). Returns null when the server cannot be asked.</summary>
public interface IInstalledModelSource
{
    Task<IReadOnlyList<string>?> InstalledModelsAsync(CancellationToken ct);
}

/// <summary>
/// Picks which installed local model to use. A configured model is used when it is installed. Otherwise the first installed model from a short
/// list of small instruction-following models that answer on a CPU is chosen. Reasoning models (such as qwen3), embedding models and cloud
/// models are never chosen automatically, and nothing is ever downloaded.
/// </summary>
public static class LocalModelChoice
{
    public static readonly string[] Preference = { "granite3.3:2b", "llama3.2:3b", "llama3.2:1b", "gemma3:4b", "gemma3:1b", "phi4-mini" };

    public static bool IsLocalName(string name) =>
        !string.IsNullOrWhiteSpace(name) && !name.EndsWith(":cloud", StringComparison.OrdinalIgnoreCase) && !name.EndsWith("-cloud", StringComparison.OrdinalIgnoreCase);

    // Ollama lists an untagged model as "name:latest".
    public static string Normalize(string name) => name.Trim().EndsWith(":latest", StringComparison.OrdinalIgnoreCase) ? name.Trim()[..^7] : name.Trim();

    /// <returns>The models to use, best first; empty when nothing suitable is installed.</returns>
    public static IReadOnlyList<string> Resolve(IReadOnlyList<string> configured, IReadOnlyList<string> installed)
    {
        var have = installed.Where(IsLocalName).Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var keep = configured.Where(m => IsLocalName(m) && have.Contains(Normalize(m))).ToList();
        if (keep.Count > 0) return keep;
        var pick = Preference.FirstOrDefault(have.Contains);
        return pick is null ? Array.Empty<string>() : new[] { pick };
    }
}
