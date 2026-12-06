using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Options;
using MovieTV.Web.Services.AI;
using MovieTV.Web.Services.AI.Providers;
using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

/// <summary>Sequential rotation of free providers, quota exhaustion, offline handling and the fallbacks. SIMULATED providers only.</summary>
public class AiRotationTests
{
    private static RouteRequest Req(string user) => RouterRig.Request(AiDataClass.PublicCatalog, AiCapability.Compare, user);

    private static FakeLlm Exhausted(string id, QuotaExhaustion x) => new(id)
    {
        Handler = (_, _) => throw new LlmFailureException(LlmFailureKind.RateLimited, "fake", 429) { Exhaustion = x },
    };

    private static Spec[] Chain(params FakeLlm[] clouds) =>
        clouds.Select((c, i) => new Spec(c.ProviderId, c, Priority: i + 1))
            .Append(new Spec("ollama-local", new FakeLlm("ollama-local"), AiPool.Local, Member: true, Priority: 1)).ToArray();

    // ---- rotation ---------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Exhausted_allowances_rotate_through_every_cloud_provider_then_the_local_model_and_are_not_retried()
    {
        var day = new QuotaExhaustion(QuotaKind.Daily, null, "test");
        var clouds = new[] { "a", "b", "c", "d", "e" }.Select(n => Exhausted(n, day)).ToArray();   // well over three providers
        var rig = RouterRig.Create(Chain(clouds));
        var first = await rig.Router.RouteAsync(Req("1"));
        Assert.Equal("ollama-local", first.ProviderId);
        Assert.Equal(new[] { "a", "b", "c", "d", "e", "ollama-local" }, first.Attempts.Select(x => x.ProviderId));
        rig.Time.Advance(TimeSpan.FromDays(40));                                                       // an unknown reset never expires by itself
        await rig.Router.RouteAsync(Req("2"));
        Assert.All(clouds, c => Assert.Equal(1, c.Calls));
    }

    [Fact]
    public async Task A_known_reset_time_brings_the_provider_back_and_an_administrator_reset_does_too()
    {
        var time = new TestTime();   // same start as the rig's clock
        var a = Exhausted("a", new QuotaExhaustion(QuotaKind.Daily, time.GetUtcNow().AddHours(6), "test"));
        var b = Exhausted("b", new QuotaExhaustion(QuotaKind.Unspecified, null, "test"));
        var rig = RouterRig.Create(Chain(a, b));
        await rig.Router.RouteAsync(Req("1"));
        a.Returns("{\"ok\":true}"); b.Returns("{\"ok\":true}");
        Assert.Equal("ollama-local", (await rig.Router.RouteAsync(Req("2"))).ProviderId);
        rig.Time.Advance(TimeSpan.FromHours(7));
        Assert.Equal("a", (await rig.Router.RouteAsync(Req("3"))).ProviderId);

        a.Throws(LlmFailureKind.Unavailable);
        Assert.Equal("ollama-local", (await rig.Router.RouteAsync(Req("4"))).ProviderId);            // b's reset is unknown: still out
        Assert.NotNull(rig.Router.ResetQuota("nobody", "admin"));
        Assert.Null(rig.Router.ResetQuota("b", "admin"));
        Assert.Equal("b", (await rig.Router.RouteAsync(Req("5"))).ProviderId);
    }

    [Fact]
    public async Task A_server_error_or_a_plain_rate_limit_is_never_treated_as_an_exhausted_quota()
    {
        var a = new FakeLlm("a").Throws(LlmFailureKind.Unavailable, status: 500);
        var b = new FakeLlm("b").Throws(LlmFailureKind.RateLimited, TimeSpan.FromSeconds(10), 429);
        var rig = RouterRig.Create(Chain(a, b));
        await rig.Router.RouteAsync(Req("1"));
        Assert.Null(rig.Quota.Snapshot("a", "m1", null, null).Exhausted); Assert.Null(rig.Quota.Snapshot("b", "m1", null, null).Exhausted);
        a.Returns("{\"ok\":true}"); rig.Time.Advance(TimeSpan.FromSeconds(11));
        Assert.Equal("a", (await rig.Router.RouteAsync(Req("2"))).ProviderId);
        Assert.DoesNotContain(rig.Drain().Events, e => e.Kind == QuotaSignals.ExhaustedEvent);
    }

    [Fact]
    public async Task The_local_model_is_tried_only_after_every_cloud_provider_has_had_its_turn()
    {
        var failing = new[] { "a", "b", "c", "d" }.Select(n => new FakeLlm(n).Throws(LlmFailureKind.Unavailable)).ToArray();
        var rig = RouterRig.Create(Chain(failing));
        Assert.Equal("ollama-local", (await rig.Router.RouteAsync(Req("1"))).ProviderId);
        Assert.All(failing, x => Assert.Equal(1, x.Calls));

        var bad = new FakeLlm("a").Throws(LlmFailureKind.InvalidRequest); var other = new FakeLlm("b").Throws(LlmFailureKind.Unavailable);
        var r = await RouterRig.Create(Chain(bad, other)).Router.RouteAsync(Req("1"));
        Assert.Equal(new[] { "a", "b", "ollama-local" }, r.Attempts.Select(x => x.ProviderId));
    }

    // ---- connectivity -----------------------------------------------------------------------------------------------
    private sealed class Offline : IConnectivity
    {
        public bool IsOnline => false;
        public void ReportUnreachable(string providerId) { }
        public void ReportReachable() { }
    }

    [Fact]
    public async Task Without_internet_the_cloud_is_skipped_and_the_local_model_answers()
    {
        var cloud = new FakeLlm("a");
        var rig = RouterRig.Create(Chain(cloud));
        var router = new AiRouter(rig.Registry, rig.Settings, rig.Quota, rig.Health, rig.Cache, rig.Log, Microsoft.Extensions.Options.Options.Create(rig.Options), rig.Time, new Offline());
        Assert.Equal("ollama-local", (await router.RouteAsync(Req("1"))).ProviderId);
        Assert.Equal(0, cloud.Calls);
        var plan = await router.PlanAsync(AiDataClass.PublicCatalog);
        Assert.False(plan.Online);
        Assert.Equal("no internet connection", plan.Steps.Single(s => s.ProviderId == "a").Reason);
    }

    [Fact]
    public void Two_different_providers_failing_to_connect_means_offline_for_a_short_while()
    {
        var time = new TestTime(); var up = true;
        var c = new ConnectivityMonitor(time, () => up);
        c.ReportUnreachable("a"); c.ReportUnreachable("a");
        Assert.True(c.IsOnline);                                       // one provider alone may just be down
        c.ReportUnreachable("b");
        Assert.False(c.IsOnline);
        time.Advance(ConnectivityMonitor.OfflineFor + TimeSpan.FromSeconds(1));
        Assert.True(c.IsOnline);
        up = false; Assert.False(c.IsOnline);
    }

    // ---- fallbacks --------------------------------------------------------------------------------------------------
    [Fact]
    public async Task When_the_local_model_fails_too_the_demo_AI_answers_a_public_request_and_is_labelled_as_such()
    {
        var local = new FakeLlm("ollama-local").Throws(LlmFailureKind.Timeout);
        var rig = RouterRig.Create(new Spec("ollama-local", local, AiPool.Local, Member: true));
        var r = await new RoutedAIProvider(rig.Router).CompareAsync(new MovieTV.Web.Models.AI.ComparisonRequest(new[] { CmpFx.Film(1, "A"), CmpFx.Film(2, "B") }));
        Assert.True(r.Provider.IsMock); Assert.Equal(1, local.Calls);
    }

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "t";
        public string ContentRootPath { get; set; } = ".";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    [Theory]
    [InlineData("Development", true)] [InlineData("Testing", true)] [InlineData("Production", false)] [InlineData("Staging", false)]
    public void The_demo_fallback_is_allowed_only_in_development_and_testing_unless_configured(string environment, bool allowed)
    {
        bool Resolve(string? configured)
        {
            var services = new ServiceCollection();
            services.AddSingleton<IHostEnvironment>(new Env(environment));
            services.AddAiServices(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AiProviders:DemoFallbackEnabled"] = configured }).Build());
            using var sp = services.BuildServiceProvider();
            return sp.GetRequiredService<IOptions<AiProvidersOptions>>().Value.DemoFallbackEnabled!.Value;
        }
        Assert.Equal(allowed, Resolve(null));
        Assert.True(Resolve("true")); Assert.False(Resolve("false"));
    }

    // ---- quota signals (stubbed HTTP) -------------------------------------------------------------------------------
    private static async Task<LlmFailureException> Call(string id, HttpStatusCode status, string body, params (string, string)[] headers)
    {
        var h = new AiStubHandler
        {
            OnSend = (_, _) =>
            {
                var res = AiStubHandler.Json(status, body);
                foreach (var (n, v) in headers) res.Headers.TryAddWithoutValidation(n, v);
                return Task.FromResult(res);
            },
        };
        var c = new OpenAiCompatibleClient(id, new HttpClient(h), "https://x.example.test/v1", "k");
        return await Assert.ThrowsAsync<LlmFailureException>(() => c.CompleteAsync(new LlmRequest("m", new[] { new LlmMessage("user", "x") }, 50, true, TimeSpan.FromSeconds(5)), default));
    }

    [Fact]
    public async Task Documented_exhaustion_signals_are_recognised()
    {
        var cf = await Call("cloudflare", HttpStatusCode.TooManyRequests, "{\"errors\":[{\"code\":3036,\"message\":\"x\"}]}");
        Assert.Equal(QuotaKind.Daily, cf.Exhaustion!.Kind); Assert.Equal(TimeSpan.Zero, cf.Exhaustion.ResetAt!.Value.TimeOfDay);

        var groq = await Call("groq", HttpStatusCode.TooManyRequests, "{}", ("x-ratelimit-remaining-requests", "0"), ("x-ratelimit-reset-requests", "2h5m1.5s"));
        Assert.Equal(QuotaKind.Daily, groq.Exhaustion!.Kind); Assert.InRange((groq.Exhaustion.ResetAt!.Value - DateTimeOffset.UtcNow).TotalMinutes, 124, 126);

        var yearly = await Call("ovh-anonymous", HttpStatusCode.TooManyRequests, "{}", ("x-ratelimit-remaining-year", "0"), ("Retry-After", "2350631"));
        Assert.Equal(QuotaKind.Yearly, yearly.Exhaustion!.Kind);

        var reset = DateTimeOffset.UtcNow.AddHours(9).ToUnixTimeMilliseconds().ToString();
        var or = await Call("openrouter-free", HttpStatusCode.TooManyRequests, "{}", ("X-RateLimit-Remaining", "0"), ("X-RateLimit-Reset", reset));
        Assert.Equal(QuotaKind.Daily, or.Exhaustion!.Kind);
    }

    [Theory]
    [InlineData("cloudflare", "{\"errors\":[{\"code\":3040}]}")]      // capacity, temporary
    [InlineData("groq", "{}")]
    [InlineData("gemini-free", "{\"error\":{\"status\":\"RESOURCE_EXHAUSTED\"}}")]   // the same status covers per-minute limits
    public async Task An_ordinary_429_stays_a_temporary_rate_limit(string id, string body)
    {
        var ex = await Call(id, HttpStatusCode.TooManyRequests, body, ("Retry-After", "20"));
        Assert.Equal(LlmFailureKind.RateLimited, ex.Kind); Assert.Null(ex.Exhaustion);
        Assert.DoesNotContain("RESOURCE", ex.Message);                 // the body is never carried into the error
    }

    [Fact]
    public void Monthly_limits_outlast_the_day_and_reset_with_the_month()
    {
        var time = new TestTime(); var q = new QuotaTracker(time);       // 28 November
        Assert.True(q.TryStartAttempt("p", "m", null, null, null, 1, null));
        time.Advance(TimeSpan.FromDays(1));
        Assert.Contains("monthly request limit", q.LimitReason("p", "m", null, null, null, 1, null));
        time.Advance(TimeSpan.FromDays(3));
        Assert.Null(q.LimitReason("p", "m", null, null, null, 1, null));
    }

    // ---- persistence ------------------------------------------------------------------------------------------------
    [Fact]
    public async Task Exhaustion_and_usage_survive_a_restart_and_an_administrator_reset_is_remembered()
    {
        var path = Path.Combine(Path.GetTempPath(), $"movietv-quota-{Guid.NewGuid():N}.db");
        try
        {
            AiDbContext New() => new(new DbContextOptionsBuilder<AiDbContext>().UseSqlite($"Data Source={path}", o => o.MigrationsHistoryTable(AiDbContext.HistoryTable)).Options);
            var now = DateTime.UtcNow;
            await using (var db = New())
            {
                await db.Database.MigrateAsync();
                db.AiProviderEvents.Add(new AiProviderEvent { CreatedUtc = now, Kind = QuotaSignals.ExhaustedEvent, ProviderId = "groq", Model = "m", Detail = QuotaSignals.Encode(new QuotaExhaustion(QuotaKind.Unspecified, null, "test")) });
                db.AiProviderEvents.Add(new AiProviderEvent { CreatedUtc = now.AddDays(-2), Kind = QuotaSignals.ExhaustedEvent, ProviderId = "cloudflare", Model = "m", Detail = QuotaSignals.Encode(new QuotaExhaustion(QuotaKind.Daily, new DateTimeOffset(now.AddDays(-1)), "test")) });
                db.AiUsageRecords.Add(new AiUsageRecord { CreatedUtc = now, Gateway = "ovh-anonymous", Model = "m", Independence = "independent", Capability = "Compare", DataClass = "PublicCatalog", Outcome = "success", InputTokens = 7 });
                await db.SaveChangesAsync();
            }
            var restored = new QuotaTracker();
            await using (var db = New()) await QuotaState.RestoreAsync(db, restored, now);
            Assert.NotNull(restored.Snapshot("groq", "m", null, null).Exhausted);
            Assert.Null(restored.Snapshot("cloudflare", "m", null, null).Exhausted);                 // its reset time has passed
            Assert.Equal(1, restored.Snapshot("ovh-anonymous", "m", null, null).RequestsToday);

            await using (var db = New())
            {
                db.AiProviderEvents.Add(new AiProviderEvent { CreatedUtc = now.AddSeconds(1), Kind = QuotaSignals.ResetEvent, ProviderId = "groq" });
                await db.SaveChangesAsync();
            }
            var after = new QuotaTracker();
            await using (var db = New()) await QuotaState.RestoreAsync(db, after, now.AddSeconds(2));
            Assert.Null(after.Snapshot("groq", "m", null, null).Exhausted);
        }
        finally { SqliteConnection.ClearAllPools(); try { File.Delete(path); } catch (IOException) { } }
    }

    // ---- paid providers ---------------------------------------------------------------------------------------------
    [Fact]
    public async Task Paid_and_trial_providers_never_appear_in_the_rotation()
    {
        var rig = RouterRig.Create();
        var router = new AiRouter(new AiProviderRegistry(), new AiProviderSettingsStore(Microsoft.Extensions.Options.Options.Create(rig.Options),
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), new AiProviderRegistry(), rig.Health, rig.Log),
            rig.Quota, rig.Health, rig.Cache, rig.Log, Microsoft.Extensions.Options.Options.Create(rig.Options), rig.Time);
        var plan = await router.PlanAsync(AiDataClass.PublicCatalog);
        var paid = ProviderCatalog.All.Where(d => d.Class is ProviderClass.PaidOnly or ProviderClass.TrialOnly).Select(d => d.Id).ToHashSet();
        Assert.DoesNotContain(plan.Steps, s => paid.Contains(s.ProviderId));
        var order = plan.Steps.Select(s => s.Pool).ToList();
        Assert.True(order.LastIndexOf("Primary") < order.IndexOf("Local"));                            // cloud first, then local
        Assert.Equal("ollama-local", plan.Steps.First(s => s.Pool == "Local").ProviderId);             // Ollama leads the local pool
    }
}
