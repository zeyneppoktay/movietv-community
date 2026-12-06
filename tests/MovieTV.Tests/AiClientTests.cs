using System.Net;
using System.Text;
using System.Text.Json;
using MovieTV.Web.Services.AI.Providers;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

internal sealed class AiStubHandler : HttpMessageHandler
{
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> OnSend { get; set; } = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    public HttpRequestMessage? Last { get; private set; }
    public string? LastBody { get; private set; }
    public int Calls;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        Last = request;
        LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        return await OnSend(request, ct);
    }

    public static HttpResponseMessage Json(HttpStatusCode code, string json) => new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

/// <summary>The two adapters against a stubbed HTTP layer. No network and no real provider is contacted.</summary>
public class AiClientTests
{
    private const string Key = "KEY-SECRET-123";
    private const string Prompt = "PROMPT-SECRET-999";

    private static LlmRequest Req(int timeoutMs = 5000, bool json = true) =>
        new("model-x", new[] { new LlmMessage("system", "be brief"), new LlmMessage("user", Prompt) }, 321, json, TimeSpan.FromMilliseconds(timeoutMs));

    private static (OpenAiCompatibleClient C, AiStubHandler H) OpenAi(string? key = Key)
    {
        var h = new AiStubHandler();
        return (new OpenAiCompatibleClient("groq", new HttpClient(h), "https://api.example.test/openai/v1/", key), h);
    }

    private const string Good = "{\"model\":\"model-x\",\"choices\":[{\"message\":{\"content\":\"{\\\"ok\\\":true}\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":12,\"completion_tokens\":7}}";

    // ---- OpenAI-compatible: success ---------------------------------------------------------------------------------
    [Fact]
    public async Task A_successful_call_sends_the_documented_request_and_returns_provider_reported_usage()
    {
        var (c, h) = OpenAi();
        h.OnSend = (_, _) => Task.FromResult(AiStubHandler.Json(HttpStatusCode.OK, Good));
        var r = await c.CompleteAsync(Req(), default);

        Assert.Equal("{\"ok\":true}", r.Text); Assert.Equal(new LlmUsage(12, 7, false), r.Usage);
        Assert.Equal("https://api.example.test/openai/v1/chat/completions", h.Last!.RequestUri!.ToString());
        Assert.Equal("Bearer", h.Last.Headers.Authorization!.Scheme);
        using var body = JsonDocument.Parse(h.LastBody!);
        Assert.Equal("model-x", body.RootElement.GetProperty("model").GetString());
        Assert.Equal(321, body.RootElement.GetProperty("max_tokens").GetInt32());              // the output token cap is sent
        Assert.Equal("json_object", body.RootElement.GetProperty("response_format").GetProperty("type").GetString());
        Assert.False(body.RootElement.GetProperty("stream").GetBoolean());
    }

    [Fact]
    public async Task Without_a_key_no_authorization_header_is_sent_and_json_mode_can_be_left_out()
    {
        var (c, h) = OpenAi(key: null);
        h.OnSend = (_, _) => Task.FromResult(AiStubHandler.Json(HttpStatusCode.OK, Good));
        await c.CompleteAsync(Req(json: false), default);
        Assert.Null(h.Last!.Headers.Authorization);
        Assert.False(JsonDocument.Parse(h.LastBody!).RootElement.TryGetProperty("response_format", out _));
    }

    [Fact]
    public async Task Usage_that_the_provider_does_not_report_is_estimated_and_flagged_as_estimated()
    {
        var (c, h) = OpenAi();
        h.OnSend = (_, _) => Task.FromResult(AiStubHandler.Json(HttpStatusCode.OK, "{\"choices\":[{\"message\":{\"content\":\"{}\"},\"finish_reason\":\"stop\"}]}"));
        var r = await c.CompleteAsync(Req(), default);
        Assert.True(r.Usage.Estimated); Assert.True(r.Usage.InputTokens > 0);
    }

    [Fact]
    public async Task Provider_reported_quota_upstream_host_and_cost_are_passed_through_when_present_and_absent_otherwise()
    {
        var (c, h) = OpenAi();
        h.OnSend = (_, _) =>
        {
            var resp = AiStubHandler.Json(HttpStatusCode.OK, "{\"provider\":\"SomeHost\",\"choices\":[{\"message\":{\"content\":\"{}\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":3,\"completion_tokens\":4,\"cost\":0.00021}}");
            resp.Headers.Add("x-ratelimit-remaining-requests", "118"); resp.Headers.Add("x-ratelimit-remaining-tokens", "5000");
            return Task.FromResult(resp);
        };
        var r = await c.CompleteAsync(Req(), default);
        Assert.Equal("SomeHost", r.UpstreamHost); Assert.Equal(0.00021, r.BilledUsd);
        Assert.Equal(118, r.Quota!.RemainingRequests); Assert.Equal(5000, r.Quota.RemainingTokens);

        h.OnSend = (_, _) => Task.FromResult(AiStubHandler.Json(HttpStatusCode.OK, Good));
        var plain = await c.CompleteAsync(Req(), default);
        Assert.Null(plain.UpstreamHost); Assert.Null(plain.BilledUsd); Assert.Null(plain.Quota);   // nothing is invented
    }

    // ---- OpenAI-compatible: failures --------------------------------------------------------------------------------
    [Theory]
    [InlineData(429, LlmFailureKind.RateLimited)] [InlineData(401, LlmFailureKind.AuthFailed)] [InlineData(402, LlmFailureKind.AuthFailed)] [InlineData(403, LlmFailureKind.AuthFailed)]
    [InlineData(400, LlmFailureKind.InvalidRequest)] [InlineData(422, LlmFailureKind.InvalidRequest)] [InlineData(404, LlmFailureKind.UnsupportedModel)]
    [InlineData(408, LlmFailureKind.Timeout)] [InlineData(504, LlmFailureKind.Timeout)] [InlineData(500, LlmFailureKind.Unavailable)] [InlineData(502, LlmFailureKind.Unavailable)] [InlineData(503, LlmFailureKind.Unavailable)]
    public async Task Http_errors_are_classified_and_never_leak_the_prompt_the_key_or_the_response_body(int status, LlmFailureKind expected)
    {
        var (c, h) = OpenAi();
        h.OnSend = (_, _) => Task.FromResult(AiStubHandler.Json((HttpStatusCode)status, $"{{\"error\":\"echo {Prompt} and {Key}\"}}"));
        var ex = await Assert.ThrowsAsync<LlmFailureException>(() => c.CompleteAsync(Req(), default));
        Assert.Equal(expected, ex.Kind); Assert.Equal(status, ex.HttpStatus);
        Assert.DoesNotContain(Prompt, ex.ToString()); Assert.DoesNotContain(Key, ex.ToString());
    }

    [Fact]
    public async Task Retry_After_seconds_are_read_from_a_429()
    {
        var (c, h) = OpenAi();
        h.OnSend = (_, _) => { var r = AiStubHandler.Json((HttpStatusCode)429, "{}"); r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(17)); return Task.FromResult(r); };
        var ex = await Assert.ThrowsAsync<LlmFailureException>(() => c.CompleteAsync(Req(), default));
        Assert.Equal(TimeSpan.FromSeconds(17), ex.RetryAfter);
    }

    [Fact]
    public async Task A_slow_provider_times_out_but_a_cancelled_caller_is_not_a_provider_failure()
    {
        var (c, h) = OpenAi();
        h.OnSend = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; };
        var ex = await Assert.ThrowsAsync<LlmFailureException>(() => c.CompleteAsync(Req(timeoutMs: 60), default));
        Assert.Equal(LlmFailureKind.Timeout, ex.Kind);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(60));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.CompleteAsync(Req(timeoutMs: 60_000), cts.Token));
    }

    [Fact]
    public async Task A_network_failure_is_unavailable()
    {
        var (c, h) = OpenAi();
        h.OnSend = (_, _) => throw new HttpRequestException("connection refused");
        Assert.Equal(LlmFailureKind.Unavailable, (await Assert.ThrowsAsync<LlmFailureException>(() => c.CompleteAsync(Req(), default))).Kind);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"choices\":[]}")]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"\"},\"finish_reason\":\"stop\"}]}")]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"{\\\"a\\\":\"},\"finish_reason\":\"length\"}]}")]
    public async Task A_reply_that_is_empty_broken_or_cut_off_by_the_token_cap_is_malformed_output(string body)
    {
        var (c, h) = OpenAi();
        h.OnSend = (_, _) => Task.FromResult(AiStubHandler.Json(HttpStatusCode.OK, body));
        var ex = await Assert.ThrowsAsync<LlmFailureException>(() => c.CompleteAsync(Req(), default));
        Assert.Equal(LlmFailureKind.MalformedOutput, ex.Kind);
    }

    // ---- Ollama (local, CPU only) -----------------------------------------------------------------------------------
    private static (OllamaClient C, AiStubHandler H) Ollama()
    {
        var h = new AiStubHandler();
        return (new OllamaClient("ollama-local", new HttpClient(h), "http://127.0.0.1:11434"), h);
    }

    [Fact]
    public void Ollama_is_only_ever_reached_on_a_loopback_address()
    {
        Assert.Throws<ArgumentException>(() => new OllamaClient("ollama-local", new HttpClient(), "https://ollama.example.com"));
        Assert.Throws<ArgumentException>(() => new OllamaClient("ollama-local", new HttpClient(), "http://192.168.1.20:11434"));
        _ = new OllamaClient("ollama-local", new HttpClient(), "http://localhost:11434");
        _ = new OllamaClient("ollama-local", new HttpClient(), "http://[::1]:11434");
    }

    [Fact]
    public async Task An_ollama_request_is_cpu_only_non_streaming_json_and_capped_and_usage_is_exact()
    {
        var (c, h) = Ollama();
        h.OnSend = (_, _) => Task.FromResult(AiStubHandler.Json(HttpStatusCode.OK, "{\"message\":{\"role\":\"assistant\",\"content\":\"{\\\"ok\\\":1}\"},\"done\":true,\"done_reason\":\"stop\",\"prompt_eval_count\":42,\"eval_count\":9}"));
        var r = await c.CompleteAsync(Req(), default);
        Assert.Equal(new LlmUsage(42, 9, false), r.Usage);
        Assert.Equal("http://127.0.0.1:11434/api/chat", h.Last!.RequestUri!.ToString());
        using var body = JsonDocument.Parse(h.LastBody!); var root = body.RootElement; var options = root.GetProperty("options");
        Assert.Equal(0, options.GetProperty("num_gpu").GetInt32());                            // CPU only: no GPU is ever requested
        Assert.Equal(321, options.GetProperty("num_predict").GetInt32()); Assert.Equal(0, options.GetProperty("temperature").GetInt32());
        Assert.False(root.GetProperty("stream").GetBoolean()); Assert.Equal("json", root.GetProperty("format").GetString());
        Assert.False(root.GetProperty("think").GetBoolean());                                  // reasoning is switched off so the output cap is not spent on hidden thinking
        Assert.True(c.MaxPromptChars is > 5000 and < 12000);                                   // sized for the small default context window
    }

    [Theory]
    [InlineData("llama3.2:cloud")] [InlineData("gpt-oss-cloud")] [InlineData("QWEN:CLOUD")]
    public async Task Cloud_models_are_refused_so_a_prompt_can_never_leave_the_machine_through_this_client(string model)
    {
        var (c, h) = Ollama();
        var ex = await Assert.ThrowsAsync<LlmFailureException>(() => c.CompleteAsync(Req() with { Model = model }, default));
        Assert.Equal(LlmFailureKind.InvalidRequest, ex.Kind); Assert.Equal(0, h.Calls);          // refused before any request is made
    }

    [Theory]
    [InlineData(404, LlmFailureKind.UnsupportedModel)] [InlineData(503, LlmFailureKind.Unavailable)] [InlineData(500, LlmFailureKind.Unavailable)] [InlineData(400, LlmFailureKind.InvalidRequest)]
    public async Task Ollama_errors_are_classified_a_missing_model_is_unsupported_and_an_overloaded_server_is_unavailable(int status, LlmFailureKind expected)
    {
        var (c, h) = Ollama();
        h.OnSend = (_, _) => Task.FromResult(AiStubHandler.Json((HttpStatusCode)status, "{}"));
        Assert.Equal(expected, (await Assert.ThrowsAsync<LlmFailureException>(() => c.CompleteAsync(Req(), default))).Kind);
    }

    [Fact]
    public async Task Ollama_connection_failure_slow_model_and_cut_off_replies_are_handled()
    {
        var (c, h) = Ollama();
        h.OnSend = (_, _) => throw new HttpRequestException("refused");
        Assert.Equal(LlmFailureKind.Unavailable, (await Assert.ThrowsAsync<LlmFailureException>(() => c.CompleteAsync(Req(), default))).Kind);
        h.OnSend = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; };
        Assert.Equal(LlmFailureKind.Timeout, (await Assert.ThrowsAsync<LlmFailureException>(() => c.CompleteAsync(Req(timeoutMs: 60), default))).Kind);
        h.OnSend = (_, _) => Task.FromResult(AiStubHandler.Json(HttpStatusCode.OK, "{\"message\":{\"content\":\"{\\\"a\\\":\"},\"done_reason\":\"length\"}"));
        Assert.Equal(LlmFailureKind.MalformedOutput, (await Assert.ThrowsAsync<LlmFailureException>(() => c.CompleteAsync(Req(), default))).Kind);
    }

    [Fact]
    public async Task The_local_availability_probe_never_sends_a_prompt()
    {
        var (c, h) = Ollama();
        h.OnSend = (_, _) => Task.FromResult(AiStubHandler.Json(HttpStatusCode.OK, "{\"models\":[]}"));
        Assert.True(await c.IsAvailableAsync(default));
        Assert.EndsWith("/api/tags", h.Last!.RequestUri!.ToString()); Assert.Equal(HttpMethod.Get, h.Last.Method); Assert.Null(h.LastBody);
        h.OnSend = (_, _) => throw new HttpRequestException("down");
        Assert.False(await c.IsAvailableAsync(default));
    }
}
