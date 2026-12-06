using System.Text.Json;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

/// <summary>
/// The router's behaviour, with fake providers only: selection, the privacy gate, every fallback condition, the circuit breaker, bounded
/// attempts, the public-only cache, and what the usage rows record. No network, no real provider, no real member data.
/// </summary>
public class AiRouterTests
{
    private static readonly RouteRequest Public = RouterRig.Request(AiDataClass.PublicCatalog);
    private static readonly RouteRequest Member = RouterRig.Request(AiDataClass.MemberDerived);

    // ---- 1. success -------------------------------------------------------------------------------------------------
    [Fact]
    public async Task A_successful_primary_provider_answers_and_is_the_only_one_called()
    {
        var a = new FakeLlm("a"); var b = new FakeLlm("b");
        var rig = RouterRig.Create(new Spec("a", a, Priority: 1), new Spec("b", b, Priority: 2));
        var r = await rig.Router.RouteAsync(Public);
        Assert.True(r.Handled); Assert.Equal("a", r.ProviderId); Assert.False(r.Info!.IsMock);
        Assert.Equal(1, a.Calls); Assert.Equal(0, b.Calls);          // nothing else is called once a provider has answered
        Assert.Equal(1, rig.Quota.Snapshot("a", "m1", null, null).RequestsToday);
    }

    // ---- 2. quota / rate limit --------------------------------------------------------------------------------------
    [Fact]
    public async Task A_429_moves_on_to_the_next_provider_and_the_Retry_After_wait_is_respected()
    {
        var a = new FakeLlm("a").Throws(LlmFailureKind.RateLimited, TimeSpan.FromSeconds(30), 429);
        var b = new FakeLlm("b");
        var rig = RouterRig.Create(new Spec("a", a, Priority: 1), new Spec("b", b, Priority: 2));

        var first = await rig.Router.RouteAsync(Public);
        Assert.Equal("b", first.ProviderId); Assert.Equal(1, a.Calls);
        var second = await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, user: "another"));
        Assert.Equal("b", second.ProviderId); Assert.Equal(1, a.Calls);                 // still inside the 30 seconds: A is not even tried

        rig.Time.Advance(TimeSpan.FromSeconds(31));
        a.Returns("{\"ok\":true}");
        var third = await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, user: "third"));
        Assert.Equal("a", third.ProviderId);                                            // the wait is over
        Assert.Contains(rig.Drain().Events, e => e.Kind == "rate_limited" && e.ProviderId == "a");
    }

    [Fact]
    public async Task A_provider_that_reports_zero_remaining_is_skipped_and_a_configured_daily_limit_is_enforced()
    {
        var a = new FakeLlm("a").Returns("{\"ok\":true}", quota: new LlmQuotaReport(0, null, null));
        var b = new FakeLlm("b");
        var rig = RouterRig.Create(new Spec("a", a, Priority: 1), new Spec("b", b, Priority: 2));
        Assert.Equal("a", (await rig.Router.RouteAsync(Public)).ProviderId);
        Assert.Equal("b", (await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, user: "x"))).ProviderId);   // reported remaining = 0

        var c = new FakeLlm("c"); var d = new FakeLlm("d");
        var rig2 = RouterRig.Create(new Spec("c", c, Priority: 1, DailyRequests: 1), new Spec("d", d, Priority: 2));
        await rig2.Router.RouteAsync(Public);
        Assert.Equal("d", (await rig2.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, user: "y"))).ProviderId);       // estimated limit used up
        Assert.Equal("estimated", rig2.Quota.Snapshot("c", "m1", 1, null).State);
    }

    // ---- 3. several providers fail, 4. mock final fallback ----------------------------------------------------------
    [Fact]
    public async Task When_every_provider_fails_nothing_is_handled_and_the_caller_is_told_why()
    {
        var a = new FakeLlm("a").Throws(LlmFailureKind.Unavailable, status: 503);
        var b = new FakeLlm("b").Throws(LlmFailureKind.Unavailable, status: 502);
        var rig = RouterRig.Create(new Spec("a", a, Priority: 1), new Spec("b", b, Priority: 2));
        var r = await rig.Router.RouteAsync(Public);
        Assert.False(r.Handled); Assert.Equal("all_failed", r.StopReason); Assert.Equal(2, r.Attempts.Count);
        rig.Router.RecordMockAnswer(r, AiCapability.Compare, AiDataClass.PublicCatalog);
        var mock = rig.Drain().Usage.Last();
        Assert.Equal("mock", mock.Gateway); Assert.Equal("mock_fallback", mock.Outcome);   // the demo AI is recorded as the demo AI, never as a real provider
    }

    [Fact]
    public async Task With_no_connected_or_enabled_provider_the_result_is_no_eligible_provider()
    {
        var a = new FakeLlm("a");
        var rig = RouterRig.Create(new Spec("a", a, Enabled: false));
        var r = await rig.Router.RouteAsync(Public);
        Assert.False(r.Handled); Assert.Equal("no_eligible_provider", r.StopReason); Assert.Equal(0, a.Calls);
    }

    // ---- 5. invalid key ---------------------------------------------------------------------------------------------
    [Fact]
    public async Task An_authentication_failure_disables_the_provider_raises_an_event_and_an_admin_can_re_enable_it()
    {
        var a = new FakeLlm("a").Throws(LlmFailureKind.AuthFailed, status: 401);
        var b = new FakeLlm("b");
        var rig = RouterRig.Create(new Spec("a", a, Priority: 1), new Spec("b", b, Priority: 2));
        Assert.Equal("b", (await rig.Router.RouteAsync(Public)).ProviderId);
        Assert.Equal("b", (await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, user: "x"))).ProviderId);
        Assert.Equal(1, a.Calls);                                                      // never tried again
        Assert.True(rig.Health.Snapshot("a").AuthDisabled);
        Assert.Contains(rig.Drain().Events, e => e.Kind == "auth_failed" && e.ProviderId == "a");

        rig.Health.Reset("a"); a.Returns("{\"ok\":true}");
        Assert.Equal("a", (await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, user: "y"))).ProviderId);
    }

    // ---- 6. a rejected request is the rejecting provider's problem; invalid input goes to nobody --------------------
    [Fact]
    public async Task A_provider_that_rejects_the_request_or_the_model_does_not_stop_the_next_one()
    {
        var a = new FakeLlm("a").Throws(LlmFailureKind.InvalidRequest, status: 400);
        var b = new FakeLlm("b").Throws(LlmFailureKind.UnsupportedModel, status: 404); var c = new FakeLlm("c");
        var rig = RouterRig.Create(new Spec("a", a, Priority: 1), new Spec("b", b, Priority: 2), new Spec("c", c, Priority: 3));
        var r = await rig.Router.RouteAsync(Public);
        Assert.Equal("c", r.ProviderId); Assert.Equal(1, a.Calls); Assert.Equal(1, b.Calls);
    }

    [Fact]
    public async Task Input_with_nothing_valid_in_it_is_sent_to_no_provider()
    {
        var a = new FakeLlm("a"); var local = new FakeLlm("ollama-local");
        var rig = RouterRig.Create(new Spec("a", a), new Spec("ollama-local", local, AiPool.Local, Member: true));
        foreach (var cls in new[] { AiDataClass.PublicCatalog, AiDataClass.MemberDerived })
        {
            var r = await rig.Router.RouteAsync(RouterRig.Request(cls, user: "   "));
            Assert.False(r.Handled); Assert.Equal("invalid_input", r.StopReason); Assert.Empty(r.Attempts);
        }
        Assert.Equal(0, a.Calls + local.Calls);
    }

    // ---- 7. timeout -------------------------------------------------------------------------------------------------
    [Fact]
    public async Task A_timeout_falls_back_and_counts_toward_the_circuit_breaker()
    {
        var a = new FakeLlm("a").Throws(LlmFailureKind.Timeout);
        var b = new FakeLlm("b");
        var rig = RouterRig.Create(new Spec("a", a, Priority: 1), new Spec("b", b, Priority: 2));
        var r = await rig.Router.RouteAsync(Public);
        Assert.Equal("b", r.ProviderId);
        Assert.Equal(1, rig.Health.Snapshot("a").ConsecutiveFailures);
        Assert.Equal("timeout", rig.Drain().Usage.First().Outcome);
    }

    // ---- 8. circuit breaker -----------------------------------------------------------------------------------------
    [Fact]
    public async Task The_circuit_opens_after_repeated_failures_blocks_the_provider_then_lets_one_trial_through()
    {
        var a = new FakeLlm("a").Throws(LlmFailureKind.Unavailable, status: 503);
        var b = new FakeLlm("b");
        var rig = RouterRig.Create(o => { o.Circuit.FailureThreshold = 2; o.Circuit.OpenSeconds = 60; }, new Spec("a", a, Priority: 1), new Spec("b", b, Priority: 2));

        await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, user: "1"));
        await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, user: "2"));
        Assert.Equal(CircuitState.Open, rig.Health.Snapshot("a").Circuit);
        Assert.Contains(rig.Drain().Events, e => e.Kind == "circuit_open");

        await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, user: "3"));
        Assert.Equal(2, a.Calls);                                                       // open: A was not called a third time

        rig.Time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(CircuitState.HalfOpen, rig.Health.Snapshot("a").Circuit);
        a.Returns("{\"ok\":true}");
        Assert.Equal("a", (await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, user: "4"))).ProviderId);   // the trial succeeds
        Assert.Equal(CircuitState.Closed, rig.Health.Snapshot("a").Circuit);
    }

    [Fact]
    public void Only_one_trial_request_is_allowed_while_the_circuit_is_half_open()
    {
        var time = new TestTime();
        var h = new ProviderHealthMonitor(new MovieTV.Web.Options.CircuitOptions { FailureThreshold = 1, OpenSeconds = 10 }, time);
        h.RecordFailure("x", LlmFailureKind.Unavailable);
        Assert.False(h.TryAcquire("x"));
        time.Advance(TimeSpan.FromSeconds(11));
        Assert.True(h.TryAcquire("x")); Assert.False(h.TryAcquire("x"));                // a second caller must wait for the trial's verdict
        h.RecordSuccess("x"); Assert.True(h.TryAcquire("x"));
    }

    // ---- 9. concurrent quota updates --------------------------------------------------------------------------------
    [Fact]
    public void Concurrent_quota_updates_lose_nothing()
    {
        var q = new QuotaTracker(new TestTime());
        Parallel.For(0, 1000, _ => q.RecordSuccess("p", "m", new LlmUsage(2, 3, false), null));
        Parallel.For(0, 200, _ => q.RecordSuccess("p", "m", new LlmUsage(1, 1, true), null));
        var s = q.Snapshot("p", "m", null, null);
        Assert.Equal(1200, s.RequestsToday);
        Assert.Equal(2200, s.InputTokensToday); Assert.Equal(3200, s.OutputTokensToday);
        Assert.Equal(400, s.EstimatedTokensToday);                                      // only the estimated usage is counted as estimated
    }

    // ---- 10. priority -----------------------------------------------------------------------------------------------
    [Fact]
    public async Task Priority_decides_the_order_within_a_pool_and_a_change_takes_effect()
    {
        var a = new FakeLlm("a"); var b = new FakeLlm("b");
        var rig = RouterRig.Create(new Spec("a", a, Priority: 10), new Spec("b", b, Priority: 20));
        Assert.Equal("a", (await rig.Router.RouteAsync(Public)).ProviderId);
        rig.Options.Providers["b"].Priority = 1; rig.Settings.Invalidate();
        Assert.Equal("b", (await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, user: "x"))).ProviderId);
    }

    // ---- privacy gate -----------------------------------------------------------------------------------------------
    [Fact]
    public async Task A_provider_without_member_approval_never_receives_a_member_derived_request()
    {
        var cloud = new FakeLlm("cloud");
        var rig = RouterRig.Create(new Spec("cloud", cloud, Public: true, Member: false));
        var r = await rig.Router.RouteAsync(Member);
        Assert.False(r.Handled); Assert.Equal("no_eligible_provider", r.StopReason);
        Assert.Equal(0, cloud.Calls);                                                   // ineligible: not called, not even once
        Assert.True((await rig.Router.RouteAsync(Public)).Handled);                     // the same provider still serves public-catalog requests
        Assert.Equal(1, cloud.Calls);
    }

    [Fact]
    public async Task Member_derived_requests_go_to_Ollama_only_even_when_a_cloud_provider_is_approved_for_them()
    {
        var ollama = new FakeLlm("ollama-local"); var cloud = new FakeLlm("cloud"); var otherLocal = new FakeLlm("other-local");
        var rig = RouterRig.Create(new Spec("ollama-local", ollama, AiPool.Local, Member: true, Priority: 500),
            new Spec("cloud", cloud, Member: true, Priority: 1), new Spec("other-local", otherLocal, AiPool.Local, Member: true, Priority: 1));

        Assert.Equal("ollama-local", (await rig.Router.RouteAsync(Member)).ProviderId);

        ollama.Throws(LlmFailureKind.Unavailable);
        var none = await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.MemberDerived, user: "2"));
        Assert.False(none.Handled);
        Assert.Equal(0, cloud.Calls + otherLocal.Calls);
        Assert.Contains(none.Skipped, s => s.ProviderId == "cloud" && s.Reason.Contains("only by Ollama"));
    }

    [Fact]
    public async Task Public_requests_prefer_the_primary_pool_and_use_local_after_it()
    {
        var local = new FakeLlm("local"); var cloud = new FakeLlm("cloud");
        var rig = RouterRig.Create(new Spec("local", local, AiPool.Local, Member: true, Priority: 1), new Spec("cloud", cloud, Priority: 100));
        Assert.Equal("cloud", (await rig.Router.RouteAsync(Public)).ProviderId);
        cloud.Throws(LlmFailureKind.Unavailable);
        Assert.Equal("local", (await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, user: "x"))).ProviderId);
    }

    // ---- bounded attempts, capacity groups, malformed output --------------------------------------------------------
    [Fact]
    public async Task More_than_three_failing_providers_do_not_leave_an_eligible_provider_untried_and_none_is_called_twice()
    {
        var failing = new[] { "a", "b", "c", "d", "e" }.Select(n => new FakeLlm(n).Throws(LlmFailureKind.Unavailable)).ToArray();
        var last = new FakeLlm("f");
        var rig = RouterRig.Create(failing.Append(last).Select((x, i) => new Spec(x.ProviderId, x, Priority: i + 1)).ToArray());
        var r = await rig.Router.RouteAsync(Public);
        Assert.Equal("f", r.ProviderId);
        Assert.Equal(new[] { "a", "b", "c", "d", "e", "f" }, r.Attempts.Select(x => x.ProviderId));
        Assert.All(failing, x => Assert.Equal(1, x.Calls));
    }

    [Fact]
    public async Task A_failed_capacity_group_is_not_retried_through_another_route_of_the_same_capacity()
    {
        var direct = new FakeLlm("direct").Throws(LlmFailureKind.Unavailable);
        var viaGateway = new FakeLlm("gateway");
        var independent = new FakeLlm("independent");
        var rig = RouterRig.Create(new Spec("direct", direct, Priority: 1, Group: "shared"), new Spec("gateway", viaGateway, Priority: 2, Group: "shared", Aggregator: true),
            new Spec("independent", independent, Priority: 3));
        var r = await rig.Router.RouteAsync(Public);
        Assert.Equal("independent", r.ProviderId);
        Assert.Equal(0, viaGateway.Calls);                                              // same upstream capacity: not a second, independent chance
    }

    [Fact]
    public async Task A_reply_that_cannot_be_used_counts_as_a_failed_attempt_and_the_next_provider_is_tried()
    {
        var a = new FakeLlm("a").Returns("this is not json"); var b = new FakeLlm("b");
        var rig = RouterRig.Create(new Spec("a", a, Priority: 1), new Spec("b", b, Priority: 2));
        var r = await rig.Router.RouteAsync(Public);
        Assert.Equal("b", r.ProviderId);
        Assert.Equal("malformed_output", rig.Drain().Usage.First().Outcome);
    }

    [Fact]
    public async Task An_unsupported_model_is_skipped_from_then_on_and_the_next_model_is_used()
    {
        var a = new FakeLlm("a");
        a.Handler = (r, _) => r.Model == "gone" ? throw new LlmFailureException(LlmFailureKind.UnsupportedModel, "no", 404) : Task.FromResult(FakeLlm.Reply("{\"ok\":true}")(r));
        var rig = RouterRig.Create(new Spec("a", a, Models: new[] { "gone", "m2" }));
        Assert.False((await rig.Router.RouteAsync(Public)).Handled);
        var next = await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, user: "x"));
        Assert.True(next.Handled); Assert.Equal("m2", next.Model);
    }

    [Fact]
    public async Task Cancelling_the_request_cancels_the_call_and_is_not_counted_as_a_provider_failure()
    {
        var a = new FakeLlm("a");
        a.Handler = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; };
        var rig = RouterRig.Create(new Spec("a", a));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Router.RouteAsync(Public, cts.Token));
        Assert.Equal(0, rig.Health.Snapshot("a").ConsecutiveFailures);
        Assert.True(rig.Health.TryAcquire("a"));
    }

    // ---- cache ------------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Public_replies_are_cached_for_the_configured_time_and_member_derived_data_never_is()
    {
        var a = new FakeLlm("a"); var local = new FakeLlm("ollama-local");
        var rig = RouterRig.Create(new Spec("a", a), new Spec("ollama-local", local, AiPool.Local, Member: true));
        var first = await rig.Router.RouteAsync(Public); var second = await rig.Router.RouteAsync(Public);
        Assert.False(first.FromCache); Assert.True(second.FromCache); Assert.Equal(1, a.Calls);
        Assert.Equal("a", second.ProviderId);                                           // a cached answer still names the provider that produced it
        var cachedRow = rig.Drain().Usage.Last();
        Assert.True(cachedRow.ServedFromCache); Assert.Equal("cached", cachedRow.Outcome); Assert.Equal(0, cachedRow.InputTokens + cachedRow.OutputTokens);

        rig.Time.Advance(TimeSpan.FromMinutes(11));                                     // the default time-to-live is 10 minutes
        Assert.False((await rig.Router.RouteAsync(Public)).FromCache); Assert.Equal(2, a.Calls);

        await rig.Router.RouteAsync(Member); await rig.Router.RouteAsync(Member);
        Assert.Equal(2, local.Calls);                                                   // member-derived: every request goes to Ollama, nothing is cached
        Assert.Equal(1, rig.Cache.Stats().Entries);
    }

    [Fact]
    public void The_cache_defaults_are_ten_minutes_and_five_hundred_entries_and_the_size_limit_evicts_the_oldest()
    {
        var o = new MovieTV.Web.Options.AiProvidersOptions();
        Assert.Equal(10, o.Cache.TtlMinutes); Assert.Equal(500, o.Cache.MaxEntries); Assert.True(o.Cache.Enabled);
        var c = new PublicCatalogCache(new MovieTV.Web.Options.CacheOptions { MaxEntries = 2, TtlMinutes = 10 }, new TestTime());
        c.Set("1", "a", "p", "m", null); c.Set("2", "b", "p", "m", null); c.Set("3", "c", "p", "m", null);
        Assert.False(c.TryGet("1", out _)); Assert.True(c.TryGet("2", out _)); Assert.True(c.TryGet("3", out _));
        var off = new PublicCatalogCache(new MovieTV.Web.Options.CacheOptions { Enabled = false }, new TestTime());
        off.Set("x", "a", "p", "m", null); Assert.False(off.TryGet("x", out _));
    }

    // ---- token caps -------------------------------------------------------------------------------------------------
    [Fact]
    public async Task The_output_token_cap_is_applied_per_capability_and_can_be_changed()
    {
        var a = new FakeLlm("ollama-local");
        var rig = RouterRig.Create(new Spec("ollama-local", a, AiPool.Local, Member: true));
        foreach (var (cap, expected) in new[] { (AiCapability.MoodInterpret, 200), (AiCapability.MoodDiscover, 800), (AiCapability.Personalized, 800), (AiCapability.Compare, 600), (AiCapability.Chat, 400) })
            await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.MemberDerived, cap, user: cap.ToString()));
        Assert.Equal(new[] { 200, 800, 800, 600, 400 }, a.Requests.Select(r => r.MaxOutputTokens));

        rig.Options.OutputTokenCaps["Chat"] = 123;
        await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.MemberDerived, AiCapability.Chat, user: "again"));
        Assert.Equal(123, a.Requests.Last().MaxOutputTokens);
    }

    // ---- 14. accurate attribution and no sensitive content in the usage rows ----------------------------------------
    [Fact]
    public async Task Usage_rows_name_the_provider_that_answered_the_fallback_and_the_quota_state()
    {
        var a = new FakeLlm("a").Throws(LlmFailureKind.RateLimited, TimeSpan.FromSeconds(5), 429);
        var b = new FakeLlm("b").Returns("{\"ok\":true}", 120, 45, upstream: "SomeHost", billed: 0.0003);
        var rig = RouterRig.Create(new Spec("a", a, Priority: 1, Group: "ga"), new Spec("b", b, Priority: 2, Group: "gb", Aggregator: true));
        var r = await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, AiCapability.Compare));
        var rows = rig.Drain().Usage;
        Assert.Equal(2, rows.Count); Assert.All(rows, x => Assert.Equal(r.RequestId, x.RequestId));
        Assert.Equal(("a", "rate_limited", 1), (rows[0].Gateway, rows[0].Outcome, rows[0].Attempt));
        Assert.Equal(("b", "success", 2), (rows[1].Gateway, rows[1].Outcome, rows[1].Attempt));
        Assert.Equal("after:rate_limited", rows[1].FallbackReason);
        Assert.Equal("SomeHost", rows[1].UpstreamHost); Assert.Equal("shared", rows[1].Independence); Assert.Equal("gb", rows[1].CapacityGroup);
        Assert.Equal((120, 45, false), (rows[1].InputTokens, rows[1].OutputTokens, rows[1].TokensEstimated));
        Assert.Equal(0.0003, rows[1].BilledUsd);                                       // a cost the provider itself reported
        Assert.Equal("Compare", rows[1].Capability); Assert.Equal("PublicCatalog", rows[1].DataClass);
        Assert.StartsWith("unknown", rows[0].QuotaState!);
    }

    [Fact]
    public async Task Usage_rows_and_events_never_contain_the_prompt_or_any_secret()
    {
        const string marker = "SECRET-PROMPT-MARKER-4471 alice@example.com";
        var a = new FakeLlm("a").Throws(LlmFailureKind.AuthFailed, status: 401); var b = new FakeLlm("b");
        var rig = RouterRig.Create(new Spec("a", a, Priority: 1), new Spec("b", b, Priority: 2));
        await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.PublicCatalog, user: marker));
        var (usage, events) = rig.Drain();
        var json = JsonSerializer.Serialize(new { usage, events });
        Assert.DoesNotContain("SECRET-PROMPT-MARKER", json); Assert.DoesNotContain("alice@example.com", json);
        Assert.DoesNotContain("apikey", json, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("Bearer", json);
    }

    [Fact]
    public void The_usage_logger_cuts_long_text_and_strips_control_characters_before_queueing()
    {
        var log = new AiUsageLogger();
        log.LogEvent("admin_change", "p", "m", new string('x', 1000) + "\r\nline");
        log.Log(new MovieTV.Web.Data.Entities.AiUsageRecord { Gateway = "g\u0007", Model = "m", Independence = "i", Capability = "c", DataClass = "d", Outcome = "o", InputTokens = -5 });
        Assert.True(log.Reader.TryRead(out var e)); Assert.Equal(300, ((MovieTV.Web.Data.Entities.AiProviderEvent)e!).Detail!.Length);
        Assert.True(log.Reader.TryRead(out var u));
        var row = (MovieTV.Web.Data.Entities.AiUsageRecord)u!; Assert.Equal("g", row.Gateway); Assert.Equal(0, row.InputTokens);
    }
}
