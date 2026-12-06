using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Web.Services.AI.Providers;

/// <summary>Rough token estimate (about 4 characters per token), used only when a provider reports no usage. Always flagged as estimated.</summary>
public static class TokenEstimator
{
    public static int Estimate(string? text) => string.IsNullOrEmpty(text) ? 0 : (text.Length + 3) / 4;
}

/// <summary>
/// One client for every provider that speaks the OpenAI chat-completions protocol (Gemini's compatibility endpoint, Groq, Cloudflare
/// Workers AI, OpenRouter, OVHcloud, and local OpenAI-compatible servers). Failures are classified into <see cref="LlmFailureKind"/>; an exception message never contains the prompt,
/// the response body or the key. Provider-reported usage, quota headers, upstream host and cost are passed through when present.
/// </summary>
public sealed class OpenAiCompatibleClient : ILlmClient
{
    private readonly HttpClient _http;
    private readonly Uri _url;
    private readonly string? _apiKey;

    public string ProviderId { get; }
    public int MaxPromptChars { get; }

    public OpenAiCompatibleClient(string providerId, HttpClient http, string baseUrl, string? apiKey, int maxPromptChars = 60_000)
    {
        ProviderId = providerId; _http = http; _apiKey = apiKey; MaxPromptChars = maxPromptChars;
        _url = new Uri(baseUrl.TrimEnd('/') + "/chat/completions");
    }

    public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);

    public async Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(request.Timeout);

        var body = new Dictionary<string, object?>
        {
            ["model"] = request.Model,
            ["messages"] = request.Messages.Select(m => new { role = m.Role, content = m.Content }).ToArray(),
            ["max_tokens"] = request.MaxOutputTokens,
            ["temperature"] = 0,
            ["stream"] = false,
        };
        if (request.JsonOutput) body["response_format"] = new { type = "json_object" };

        using var message = new HttpRequestMessage(HttpMethod.Post, _url) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        if (!string.IsNullOrEmpty(_apiKey)) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

        HttpResponseMessage response;
        try { response = await _http.SendAsync(message, HttpCompletionOption.ResponseContentRead, timeout.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new LlmFailureException(LlmFailureKind.Timeout, "The provider did not answer in time."); }
        catch (HttpRequestException ex) { throw new LlmFailureException(LlmFailureKind.Unavailable, "The provider could not be reached.", inner: ex); }

        using (response)
        {
            var status = (int)response.StatusCode;
            if (status is < 200 or > 299)
            {
                // The body of a 429 is looked at only to tell an exhausted allowance from a short limit; it is never kept or logged.
                string? limitBody = null;
                if (status == 429)
                    try { limitBody = await response.Content.ReadAsStringAsync(timeout.Token); }
                    catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { ct.ThrowIfCancellationRequested(); }
                throw Classify(status, response, limitBody);
            }

            string raw;
            try { raw = await response.Content.ReadAsStringAsync(timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new LlmFailureException(LlmFailureKind.Timeout, "The provider did not finish in time."); }

            return Parse(raw, request, response);
        }
    }

    private static LlmCompletion Parse(string raw, LlmRequest request, HttpResponseMessage response)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                throw new LlmFailureException(LlmFailureKind.MalformedOutput, "The reply had no choices.");
            var choice = choices[0];
            if (choice.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String && fr.GetString() == "length")
                throw new LlmFailureException(LlmFailureKind.MalformedOutput, "The reply was cut off by the output token cap.");
            var text = choice.TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            if (string.IsNullOrWhiteSpace(text)) throw new LlmFailureException(LlmFailureKind.MalformedOutput, "The reply was empty.");

            int? inTok = null, outTok = null; double? billed = null;
            if (root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
            {
                if (u.TryGetProperty("prompt_tokens", out var p) && p.TryGetInt32(out var pi)) inTok = pi;
                if (u.TryGetProperty("completion_tokens", out var q) && q.TryGetInt32(out var qi)) outTok = qi;
                if (u.TryGetProperty("cost", out var cost) && cost.ValueKind == JsonValueKind.Number && cost.TryGetDouble(out var cd)) billed = cd;
            }
            var reported = inTok.HasValue && outTok.HasValue;
            var usage = reported
                ? new LlmUsage(inTok!.Value, outTok!.Value, false)
                : new LlmUsage(TokenEstimator.Estimate(string.Concat(request.Messages.Select(m => m.Content))), TokenEstimator.Estimate(text), true);

            var upstream = root.TryGetProperty("provider", out var pv) && pv.ValueKind == JsonValueKind.String ? pv.GetString() : null;
            var model = root.TryGetProperty("model", out var mv) && mv.ValueKind == JsonValueKind.String ? mv.GetString() ?? request.Model : request.Model;
            return new LlmCompletion(text!, usage, model, upstream, Quota(response), billed);
        }
        catch (JsonException ex)
        {
            throw new LlmFailureException(LlmFailureKind.MalformedOutput, "The reply was not valid JSON.", inner: ex);
        }
    }

    private static LlmQuotaReport? Quota(HttpResponseMessage r)
    {
        static int? Header(HttpResponseMessage r, string name) =>
            r.Headers.TryGetValues(name, out var v) && int.TryParse(v.FirstOrDefault(), out var n) ? n : null;
        var req = Header(r, "x-ratelimit-remaining-requests");
        var tok = Header(r, "x-ratelimit-remaining-tokens");
        var reset = r.Headers.TryGetValues("x-ratelimit-reset-requests", out var rs) ? QuotaSignals.ParseDuration(rs.FirstOrDefault()) : null;
        return req is null && tok is null ? null : new LlmQuotaReport(req, tok, reset is { } d ? DateTimeOffset.UtcNow + d : null);
    }

    private LlmFailureException Classify(int status, HttpResponseMessage r, string? limitBody)
    {
        TimeSpan? retry = null;
        if (r.Headers.RetryAfter is { } ra) retry = ra.Delta ?? (ra.Date is { } d ? d - DateTimeOffset.UtcNow : null);
        var kind = status switch
        {
            429 => LlmFailureKind.RateLimited,
            401 or 402 or 403 => LlmFailureKind.AuthFailed,
            404 => LlmFailureKind.UnsupportedModel,
            408 or 504 => LlmFailureKind.Timeout,
            413 => LlmFailureKind.RequestTooLarge,   // too large for THIS provider's limits; another may take it
            >= 500 => LlmFailureKind.Unavailable,
            _ => LlmFailureKind.InvalidRequest,
        };
        return new LlmFailureException(kind, $"The provider answered HTTP {status}.", status, retry)
        {
            Exhaustion = status == 429 ? QuotaSignals.From429(ProviderId, r.Headers, limitBody, retry, DateTimeOffset.UtcNow) : null,
        };
    }
}
