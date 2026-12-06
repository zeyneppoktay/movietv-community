using System.Text.Json;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Web.Services.AI.Providers;

/// <summary>
/// A local server that speaks the OpenAI protocol (LM Studio, llama.cpp server). Loopback only and never authenticated, so a prompt
/// cannot leave this machine through this client and nothing can be billed. The server's own model list decides what is usable.
/// </summary>
public sealed class LocalOpenAiClient : ILlmClient, IInstalledModelSource
{
    private readonly HttpClient _http;
    private readonly Uri _models;
    private readonly OpenAiCompatibleClient _chat;

    public string ProviderId => _chat.ProviderId;
    public int MaxPromptChars => _chat.MaxPromptChars;

    public LocalOpenAiClient(string providerId, HttpClient http, string baseUrl, int maxPromptChars = 9_000)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var u) || !u.IsLoopback)
            throw new ArgumentException("A local server must be reached on a loopback address so prompts stay on this machine.", nameof(baseUrl));
        _http = http;
        _models = new Uri(baseUrl.TrimEnd('/') + "/models");
        _chat = new OpenAiCompatibleClient(providerId, http, baseUrl, apiKey: null, maxPromptChars);
    }

    public async Task<bool> IsAvailableAsync(CancellationToken ct) => await InstalledModelsAsync(ct) is not null;

    /// <summary>The model ids the server lists, or null when it cannot be reached.</summary>
    public async Task<IReadOnlyList<string>?> InstalledModelsAsync(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var r = await _http.GetAsync(_models, cts.Token);
            if (!r.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(cts.Token));
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return null;
            return data.EnumerateArray().Select(m => m.TryGetProperty("id", out var id) ? id.GetString() : null).OfType<string>().ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    public Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken ct) =>
        LocalModelChoice.IsLocalName(request.Model)
            ? _chat.CompleteAsync(request, ct)
            : throw new LlmFailureException(LlmFailureKind.InvalidRequest, "Cloud models are not local and are refused.");
}
