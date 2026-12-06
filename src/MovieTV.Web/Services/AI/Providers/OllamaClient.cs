using System.Text;
using System.Text.Json;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Web.Services.AI.Providers;

/// <summary>
/// Local inference through Ollama's native API (loopback only). CPU-only by construction: every request sets <c>num_gpu</c> to 0, so no
/// driver or system setting is involved. The base URL must be loopback and cloud models (":cloud") are refused, so a prompt can never
/// leave this machine through this client. Token counts are Ollama's own (exact).
/// </summary>
public sealed class OllamaClient : ILlmClient, IInstalledModelSource
{
    private readonly HttpClient _http;
    private readonly Uri _chat, _tags;
    private readonly int _numCtx;

    public string ProviderId { get; }
    public int MaxPromptChars { get; }

    public OllamaClient(string providerId, HttpClient http, string baseUrl, int numCtx = 4096)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var u) || !u.IsLoopback) throw new ArgumentException("Ollama must be reached on a loopback address so prompts stay on this machine.", nameof(baseUrl));
        ProviderId = providerId; _http = http; _numCtx = numCtx;
        var root = baseUrl.TrimEnd('/');
        _chat = new Uri(root + "/api/chat"); _tags = new Uri(root + "/api/tags");
        MaxPromptChars = (int)((numCtx - 900) * 2.8);   // leave room for the reply; about 2.8 characters per token is deliberately conservative
    }

    public async Task<bool> IsAvailableAsync(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(2));
        try { using var r = await _http.GetAsync(_tags, cts.Token); return r.IsSuccessStatusCode; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { return false; }
    }

    /// <summary>The models Ollama has installed (its /api/tags), or null when it cannot be reached. Never downloads anything.</summary>
    public async Task<IReadOnlyList<string>?> InstalledModelsAsync(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var r = await _http.GetAsync(_tags, cts.Token);
            if (!r.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(cts.Token));
            if (!doc.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array) return null;
            return models.EnumerateArray().Select(m => m.TryGetProperty("name", out var n) ? n.GetString() : null).OfType<string>().ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException) { return null; }
    }

    public async Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        if (request.Model.EndsWith(":cloud", StringComparison.OrdinalIgnoreCase) || request.Model.EndsWith("-cloud", StringComparison.OrdinalIgnoreCase))
            throw new LlmFailureException(LlmFailureKind.InvalidRequest, "Cloud models are not local and are refused.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(request.Timeout);

        var body = new Dictionary<string, object?>
        {
            ["model"] = request.Model,
            ["messages"] = request.Messages.Select(m => new { role = m.Role, content = m.Content }).ToArray(),
            ["stream"] = false,
            ["think"] = false,   // answer directly: a reasoning model (for example Qwen3) otherwise spends the whole output cap on hidden thinking and returns nothing usable
            ["keep_alive"] = "5m",
            ["options"] = new Dictionary<string, object> { ["temperature"] = 0, ["num_predict"] = request.MaxOutputTokens, ["num_ctx"] = _numCtx, ["num_gpu"] = 0 },
        };
        if (request.JsonOutput) body["format"] = "json";

        using var message = new HttpRequestMessage(HttpMethod.Post, _chat) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        HttpResponseMessage response;
        try { response = await _http.SendAsync(message, HttpCompletionOption.ResponseContentRead, timeout.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new LlmFailureException(LlmFailureKind.Timeout, "The local model did not answer in time."); }
        catch (HttpRequestException ex) { throw new LlmFailureException(LlmFailureKind.Unavailable, "The local model server could not be reached.", inner: ex); }

        using (response)
        {
            var status = (int)response.StatusCode;
            if (status is < 200 or > 299)
                throw new LlmFailureException(status switch
                {
                    404 => LlmFailureKind.UnsupportedModel,   // the model is not installed
                    400 => LlmFailureKind.InvalidRequest,
                    _ => LlmFailureKind.Unavailable,           // includes 503 "overloaded"
                }, $"The local model server answered HTTP {status}.", status);

            string raw;
            try { raw = await response.Content.ReadAsStringAsync(timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new LlmFailureException(LlmFailureKind.Timeout, "The local model did not finish in time."); }
            try
            {
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                if (root.TryGetProperty("done_reason", out var dr) && dr.ValueKind == JsonValueKind.String && dr.GetString() == "length")
                    throw new LlmFailureException(LlmFailureKind.MalformedOutput, "The reply was cut off by the output token cap.");
                var text = root.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                if (string.IsNullOrWhiteSpace(text)) throw new LlmFailureException(LlmFailureKind.MalformedOutput, "The reply was empty.");
                var inTok = root.TryGetProperty("prompt_eval_count", out var p) && p.TryGetInt32(out var pi) ? pi : (int?)null;
                var outTok = root.TryGetProperty("eval_count", out var q) && q.TryGetInt32(out var qi) ? qi : (int?)null;
                var usage = inTok.HasValue && outTok.HasValue
                    ? new LlmUsage(inTok.Value, outTok.Value, false)
                    : new LlmUsage(TokenEstimator.Estimate(string.Concat(request.Messages.Select(x => x.Content))), TokenEstimator.Estimate(text), true);
                return new LlmCompletion(text!, usage, request.Model);
            }
            catch (JsonException ex) { throw new LlmFailureException(LlmFailureKind.MalformedOutput, "The reply was not valid JSON.", inner: ex); }
        }
    }
}
