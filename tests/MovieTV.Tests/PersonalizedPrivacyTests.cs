using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Services.AI;

namespace MovieTV.Tests;

/// <summary>A member whose identity must never appear in anybody else's recommendations.</summary>
internal sealed record Identifiable(string UserName, string DisplayName, string Email, string UserId, bool Sample)
{
    public IEnumerable<string> Secrets => new[] { UserName, DisplayName, Email, UserId }.Where(s => !string.IsNullOrWhiteSpace(s));
}

internal static class PrivacyFx
{
    /// <summary>A REAL member (registered through the site, with a recognisable name and e-mail) who rates the three shared titles like the test member.</summary>
    public static async Task<Identifiable> Real(PersonalizedFactory f, string label, double[] shared, params (int Id, double Stars)[] extra)
    {
        var name = $"pv_{label}_{Guid.NewGuid():N}"[..14];
        var client = await Api.UserAsync(f, name);
        await Fy.Rate(client, 2101, shared[0]); await Fy.Rate(client, 2103, shared[1]); await Fy.Rate(client, 2301, shared[2]);
        foreach (var (id, stars) in extra) await Fy.Rate(client, id, stars);
        using var scope = f.Services.CreateScope();
        var u = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.AsNoTracking().SingleAsync(x => x.UserName == name);
        return new Identifiable(name, u.DisplayName, u.Email ?? "", u.Id, false);
    }

    /// <summary>A fictional SAMPLE member (flagged IsSample) with the same kind of ratings.</summary>
    public static async Task<Identifiable> Sample(PersonalizedFactory f, string label, double[] shared, params (int Id, double Stars)[] extra)
    {
        var name = $"smp_{label}_{Guid.NewGuid():N}"[..14];
        var id = await Verify.SeedMember(f, name, sample: true, new[] { (2101, shared[0]), (2103, shared[1]), (2301, shared[2]) }.Concat(extra).ToArray());
        return new Identifiable(name, name, "", id, true);
    }

    public static readonly double[] Like = { 5, 4.5, 2 };       // the test member's own pattern: loves drama, dislikes sci-fi
    public static readonly double[] Like2 = { 4.5, 4.5, 1.5 };

    public static async Task<HttpClient> Me(PersonalizedFactory f)
    {
        var me = await Api.UserAsync(f, AiApi.NewUser());
        await Fy.Rate(me, 2101, Like[0]); await Fy.Rate(me, 2103, Like[1]); await Fy.Rate(me, 2301, Like[2]);
        return me;
    }

    /// <summary>The response must not contain a single identifying detail of any listed member, and no property that could carry one.</summary>
    public static void AssertNoIdentity(JsonElement body, params Identifiable[] members)
    {
        var raw = body.GetRawText();
        foreach (var m in members)
            foreach (var secret in m.Secrets)
                Assert.DoesNotContain(secret, raw, StringComparison.OrdinalIgnoreCase);
        var forbidden = new[] { "userid", "username", "displayname", "email", "similarity", "supporters", "supporterids", "members", "neighbors", "neighbours", "bio" };
        var props = new List<string>(); Collect(body, props);
        Assert.Empty(props.Where(p => forbidden.Contains(p.ToLowerInvariant())));
    }

    private static void Collect(JsonElement e, List<string> names)
    {
        if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) { names.Add(p.Name); Collect(p.Value, names); }
        else if (e.ValueKind == JsonValueKind.Array) foreach (var i in e.EnumerateArray()) Collect(i, names);
    }

    public static string Evidence(JsonElement body, int id) => Fy.Find(body, id)?.GetProperty("evidence").GetString() ?? "";
}

// ---------------------------------------------------------------------------------------------------------------------------
// 5 + 6: the threshold, observed from outside through the real HTTP endpoint (no browser, no JavaScript involved)
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedPrivacyThresholdApiTests
{
    private const int SpaceThriller = 2302, DramaRomance = 2104;

    [Fact]
    public async Task Zero_supporters_no_evidence_and_nothing_to_identify()
    {
        using var f = new PersonalizedFactory();
        var me = await PrivacyFx.Me(f);
        var b = await PrivacyFx.Real(f, "b", PrivacyFx.Like);                                   // similar, but loves nothing new
        var c = await PrivacyFx.Real(f, "c", PrivacyFx.Like2);
        var body = await Fy.Ask(me);

        Assert.Null(Fy.Find(body, SpaceThriller));
        Assert.All(ForYouApi.Items(body), i => Assert.Equal(JsonValueKind.Null, i.GetProperty("evidence").ValueKind));
        Assert.False(body.GetProperty("collaborative").GetProperty("used").GetBoolean());
        PrivacyFx.AssertNoIdentity(body, b, c);
    }

    [Fact]
    public async Task One_real_supporter_is_never_revealed_the_title_gets_a_neutral_explanation_from_the_members_own_taste()
    {
        using var f = new PersonalizedFactory();
        var me = await PrivacyFx.Me(f);
        var b = await PrivacyFx.Real(f, "b", PrivacyFx.Like, (SpaceThriller, 5), (DramaRomance, 5));        // the ONLY real supporter of both titles
        var c = await PrivacyFx.Real(f, "c", PrivacyFx.Like2);                                               // a second similar real member who does not support them
        var body = await Fy.Ask(me);

        // the cross-genre title that only B vouches for is not recommended on B's account
        Assert.Null(Fy.Find(body, SpaceThriller));

        // the genre-matched title is still offered, explained ONLY from the member's own history: no hint, no claim, no signal
        var item = Fy.Find(body, DramaRomance)!.Value;
        Assert.Equal(JsonValueKind.Null, item.GetProperty("evidence").ValueKind);
        var why = item.GetProperty("explanation").GetString()!;
        Assert.Contains("Matches your taste for", why);
        Assert.Contains("“Drama One”", why);                                                      // an anchor from the member's own ratings
        Assert.DoesNotContain("similar", why, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(item.GetProperty("matchedSignals").EnumerateArray().Select(s => s.GetString()), s => s!.Contains("Similar", StringComparison.OrdinalIgnoreCase));

        Assert.All(ForYouApi.Items(body), i => Assert.Equal(JsonValueKind.Null, i.GetProperty("evidence").ValueKind));
        Assert.False(body.GetProperty("collaborative").GetProperty("used").GetBoolean());
        var raw = body.GetRawText();
        Assert.DoesNotContain("1 member", raw); Assert.DoesNotContain("1 real", raw); Assert.DoesNotContain("a member", raw, StringComparison.OrdinalIgnoreCase);
        PrivacyFx.AssertNoIdentity(body, b, c);
    }

    [Fact]
    public async Task One_real_member_who_is_the_only_neighbour_is_not_even_counted()
    {
        using var f = new PersonalizedFactory();
        var me = await PrivacyFx.Me(f);
        var only = await PrivacyFx.Real(f, "only", PrivacyFx.Like, (SpaceThriller, 5));
        var body = await Fy.Ask(me);

        var collab = body.GetProperty("collaborative");
        Assert.Equal(0, collab.GetProperty("similarMembers").GetInt32());                         // "1 similar member" would reveal that exactly one exists
        Assert.Equal(0, collab.GetProperty("sampleMembers").GetInt32());
        Assert.Contains("Not enough members with similar ratings", collab.GetProperty("status").GetString());
        Assert.Null(Fy.Find(body, SpaceThriller));
        PrivacyFx.AssertNoIdentity(body, only);
    }

    [Fact]
    public async Task Two_real_supporters_are_enough_evidence_is_shown_and_still_nobody_can_be_identified()
    {
        using var f = new PersonalizedFactory();
        var me = await PrivacyFx.Me(f);
        var b = await PrivacyFx.Real(f, "b", PrivacyFx.Like, (SpaceThriller, 5));
        var c = await PrivacyFx.Real(f, "c", PrivacyFx.Like2, (SpaceThriller, 4.5));
        var outsider = await PrivacyFx.Real(f, "d", new[] { 1.0, 1.0, 5.0 }, (SpaceThriller, 5));        // opposite taste: not similar, not counted
        var body = await Fy.Ask(me);

        Assert.Equal("2 members with similar ratings rated this 4 stars or more.", PrivacyFx.Evidence(body, SpaceThriller));
        Assert.Contains("Similar members", Fy.Find(body, SpaceThriller)!.Value.GetProperty("matchedSignals").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal(2, body.GetProperty("collaborative").GetProperty("similarMembers").GetInt32());
        Assert.True(body.GetProperty("collaborative").GetProperty("used").GetBoolean());
        PrivacyFx.AssertNoIdentity(body, b, c, outsider);
    }

    [Fact]
    public async Task One_real_plus_one_sample_member_only_the_fictional_one_is_described_and_it_is_labelled()
    {
        using var f = new PersonalizedFactory();
        var me = await PrivacyFx.Me(f);
        var real = await PrivacyFx.Real(f, "r", PrivacyFx.Like, (SpaceThriller, 5));
        var fake = await PrivacyFx.Sample(f, "s", PrivacyFx.Like, (SpaceThriller, 5));
        var body = await Fy.Ask(me);

        var item = Fy.Find(body, SpaceThriller)!.Value;                                           // backed by the sample member alone
        Assert.Equal("1 demo sample member with similar ratings rated this 4 stars or more.", item.GetProperty("evidence").GetString());
        Assert.Equal("Demo sample members with similar ratings liked it.", item.GetProperty("explanation").GetString().Split(". ", 2)[^1].TrimEnd('.') + ".");
        var signals = item.GetProperty("matchedSignals").EnumerateArray().Select(s => s.GetString()).ToList();
        Assert.Contains("Similar demo members", signals);
        Assert.DoesNotContain("Similar members", signals);                                        // never presented as real people
        var collab = body.GetProperty("collaborative");
        Assert.Equal(1, collab.GetProperty("similarMembers").GetInt32()); Assert.Equal(1, collab.GetProperty("sampleMembers").GetInt32());
        Assert.Contains("1 demo sample member with similar ratings", collab.GetProperty("status").GetString());
        PrivacyFx.AssertNoIdentity(body, real, fake);                                             // neither the real nor the fictional member's details
    }

    [Fact]
    public async Task Two_real_plus_one_sample_member_all_count_and_the_sample_one_is_flagged()
    {
        using var f = new PersonalizedFactory();
        var me = await PrivacyFx.Me(f);
        var r1 = await PrivacyFx.Real(f, "r1", PrivacyFx.Like, (SpaceThriller, 5));
        var r2 = await PrivacyFx.Real(f, "r2", PrivacyFx.Like2, (SpaceThriller, 4.5));
        var fake = await PrivacyFx.Sample(f, "s", PrivacyFx.Like, (SpaceThriller, 5));
        var body = await Fy.Ask(me);

        Assert.Equal("3 members with similar ratings rated this 4 stars or more (1 of them demo sample members).", PrivacyFx.Evidence(body, SpaceThriller));
        Assert.Equal(1, body.GetProperty("collaborative").GetProperty("sampleMembers").GetInt32());
        PrivacyFx.AssertNoIdentity(body, r1, r2, fake);
    }

    [Fact]
    public async Task Sample_members_alone_may_support_a_title_and_are_always_labelled_as_demo_members()
    {
        using var f = new PersonalizedFactory();
        var me = await PrivacyFx.Me(f);
        var s1 = await PrivacyFx.Sample(f, "s1", PrivacyFx.Like, (SpaceThriller, 5));
        var s2 = await PrivacyFx.Sample(f, "s2", PrivacyFx.Like2, (SpaceThriller, 4.5));
        var body = await Fy.Ask(me);

        Assert.Equal("2 demo sample members with similar ratings rated this 4 stars or more.", PrivacyFx.Evidence(body, SpaceThriller));
        Assert.Contains("Similar demo members", Fy.Find(body, SpaceThriller)!.Value.GetProperty("matchedSignals").EnumerateArray().Select(s => s.GetString()));
        Assert.Contains("2 demo sample members", body.GetProperty("collaborative").GetProperty("status").GetString());
        PrivacyFx.AssertNoIdentity(body, s1, s2);
    }

    [Fact]
    public async Task Going_from_two_real_supporters_to_one_removes_the_evidence_immediately()
    {
        using var f = new PersonalizedFactory();
        var me = await PrivacyFx.Me(f);
        var b = await PrivacyFx.Real(f, "b", PrivacyFx.Like, (SpaceThriller, 5));
        var c = await PrivacyFx.Real(f, "c", PrivacyFx.Like2, (SpaceThriller, 4.5));
        Assert.Equal("2 members with similar ratings rated this 4 stars or more.", PrivacyFx.Evidence(await Fy.Ask(me), SpaceThriller));

        using (var scope = f.Services.CreateScope())                                              // C changes their mind: one real supporter remains
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rating = await db.Ratings.SingleAsync(r => r.UserId == c.UserId && r.TmdbId == SpaceThriller);
            rating.Stars = 2; await db.SaveChangesAsync();
        }
        var after = await Fy.Ask(me);
        Assert.Null(Fy.Find(after, SpaceThriller));
        Assert.DoesNotContain("1 member", after.GetRawText());
        PrivacyFx.AssertNoIdentity(after, b, c);
    }
}

// ---------------------------------------------------------------------------------------------------------------------------
// 6: enforced in the server's data layer and again at the request boundary: not a UI concern
// ---------------------------------------------------------------------------------------------------------------------------
public class PersonalizedPrivacyEnforcementTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public PersonalizedPrivacyEnforcementTests(AppFactory f) => _f = f;

    private static int _block = 3_000_000;
    private static int Next() => Interlocked.Add(ref _block, 10);
    private static readonly IReadOnlySet<(int, MediaType)> None = new HashSet<(int, MediaType)>();

    private async Task<CollaborativeResult> Search(int real, int sample, bool oneLike = false)
    {
        var (a, b, loved) = (Next(), Next(), Next());
        var me = await Verify.SeedMember(_f, $"enf_me_{a}", false, (a, 5), (b, 4.5));
        for (var i = 0; i < real; i++) await Verify.SeedMember(_f, $"enf_real{i}_{a}", false, (a, 5 - i * 0.5), (b, 4.5), (loved, 5));
        for (var i = 0; i < sample; i++) await Verify.SeedMember(_f, $"enf_sample{i}_{a}", true, (a, 5 - i * 0.5), (b, 4.5), (loved, 5));
        using var scope = _f.Services.CreateScope();
        return await new CollaborativeFilter(scope.ServiceProvider.GetRequiredService<AppDbContext>()).FindAsync(me, None);
    }

    [Theory]
    //        real sample  hints  supporters  sampleSupporters  reportedNeighbours  reportedSample
    [InlineData(0, 0, 0, 0, 0, 0, 0)]      // nobody
    [InlineData(1, 0, 0, 0, 0, 0, 0)]      // ONE real member: no hint, and not even counted
    [InlineData(2, 0, 1, 2, 0, 2, 0)]      // two real members: enough
    [InlineData(3, 0, 1, 3, 0, 3, 0)]
    [InlineData(0, 1, 1, 1, 1, 1, 1)]      // one fictional member: allowed and labelled
    [InlineData(0, 3, 1, 3, 3, 3, 3)]
    [InlineData(1, 1, 1, 1, 1, 1, 1)]      // one real + one fictional: only the fictional one counts
    [InlineData(1, 3, 1, 3, 3, 3, 3)]
    [InlineData(2, 1, 1, 3, 1, 3, 1)]      // two real + one fictional: all count, the fictional one flagged
    public async Task The_data_layer_applies_the_threshold_to_hints_and_to_reported_counts(int real, int sample, int hints, int supporters, int sampleSupporters, int neighbours, int reportedSample)
    {
        var r = await Search(real, sample);
        Assert.Equal(hints, r.Hints.Count);
        if (hints > 0)
        {
            Assert.Equal(supporters, r.Hints[0].Supporters);
            Assert.Equal(sampleSupporters, r.Hints[0].SampleSupporters);
        }
        Assert.Equal(neighbours, r.NeighborCount);
        Assert.Equal(reportedSample, r.SampleNeighborCount);
        Assert.All(r.Hints, h => Assert.NotEqual(1, h.Supporters - h.SampleSupporters));              // never exactly one real member
        Assert.NotEqual(1, r.NeighborCount - r.SampleNeighborCount);
    }

    [Fact]
    public async Task Across_many_random_communities_no_hint_or_count_ever_describes_exactly_one_real_member()
    {
        for (var seed = 1; seed <= 40; seed++)
        {
            var rng = new Random(seed);
            var titles = Enumerable.Range(0, 8).Select(_ => Next()).ToList();
            using var scope = _f.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            double Stars() => 1 + rng.Next(0, 9) * 0.5;
            var meId = Guid.NewGuid().ToString("N");
            db.Users.Add(new ApplicationUser { Id = meId, UserName = $"rnd_me_{seed}_{titles[0]}", NormalizedUserName = $"RND_ME_{seed}_{titles[0]}", DisplayName = "x" });
            foreach (var t in titles.OrderBy(_ => rng.Next()).Take(5)) db.Ratings.Add(new Rating { UserId = meId, TmdbId = t, MediaType = MediaType.Movie, Stars = Stars() });
            for (var u = 0; u < 3 + rng.Next(0, 8); u++)
            {
                var id = Guid.NewGuid().ToString("N"); var isSample = rng.Next(0, 3) == 0;                   // about a third are fictional
                db.Users.Add(new ApplicationUser { Id = id, UserName = $"rnd_u{u}_{seed}_{titles[0]}", NormalizedUserName = $"RND_U{u}_{seed}_{titles[0]}", DisplayName = "y", IsSample = isSample });
                foreach (var t in titles.OrderBy(_ => rng.Next()).Take(3 + rng.Next(0, 5))) db.Ratings.Add(new Rating { UserId = id, TmdbId = t, MediaType = MediaType.Movie, Stars = Stars(), IsSample = isSample });
            }
            await db.SaveChangesAsync();

            var r = await new CollaborativeFilter(db).FindAsync(meId, None);
            Assert.All(r.Hints, h => Assert.NotEqual(1, h.Supporters - h.SampleSupporters));
            Assert.NotEqual(1, r.NeighborCount - r.SampleNeighborCount);
            Assert.All(r.Hints, h => Assert.InRange(h.SampleSupporters, 0, h.Supporters));
        }
    }

    // ---- the request boundary: even a different caller cannot hand a provider a hint that exposes one real member ----
    private static (FaultyProvider P, GuardedAIService G) Guarded() { var p = new FaultyProvider(); return (p, new GuardedAIService(p)); }

    private static PersonalizedRequest Req(CollaborativeHint hint) => new(
        AiFx.Profile(new[] { AiFx.Sig(1, MediaType.Movie, "A", 5, false, false, "Drama"), AiFx.Sig(2, MediaType.Movie, "B", 4, false, false, "Drama"), AiFx.Sig(3, MediaType.Movie, "C", 4, false, false, "Drama") }),
        new[] { AiFx.Mk(9, MediaType.Movie, "Nine", 7, "Drama") }, 5, new[] { hint });

    [Theory]
    [InlineData(1, 0)]     // exactly one real member
    [InlineData(4, 3)]     // three sample members plus exactly one real member
    public async Task A_hint_that_would_expose_exactly_one_real_member_is_rejected_before_any_provider_sees_it(int supporters, int sample)
    {
        var (p, g) = Guarded();
        var ex = await Assert.ThrowsAsync<AiRequestException>(() => g.RecommendForUserAsync(Req(new CollaborativeHint(9, MediaType.Movie, supporters, 0.6, sample))));
        Assert.Contains("at least 2 real members", ex.Message);
        Assert.Equal(0, p.Calls);
    }

    [Theory]
    [InlineData(2, 0)]     // two real
    [InlineData(5, 0)]
    [InlineData(1, 1)]     // only a sample member
    [InlineData(3, 3)]
    [InlineData(4, 2)]     // two real and two sample
    public async Task Hints_that_respect_the_threshold_are_accepted(int supporters, int sample)
    {
        var (p, g) = Guarded();
        p.Personal = _ => new PersonalizedResponse(new("X", false, "X"), new TasteSummary(3, true, new[] { "Drama" }), Array.Empty<AiRecommendation>(), null);
        await g.RecommendForUserAsync(Req(new CollaborativeHint(9, MediaType.Movie, supporters, 0.6, sample)));
        Assert.Equal(1, p.Calls);
    }

    [Fact]
    public void The_threshold_is_a_server_constant_and_the_browser_code_does_not_contain_it()
    {
        Assert.Equal(2, AiLimits.MinRealSupporters);
        var js = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "MovieTV.Web", "wwwroot", "js", "ai-foryou.js")));
        Assert.DoesNotContain("MinRealSupporters", js);
        Assert.DoesNotContain("supporters", js, StringComparison.OrdinalIgnoreCase);                  // the page only renders the sentence the server wrote
        Assert.DoesNotContain("sampleSupporters", js, StringComparison.OrdinalIgnoreCase);
    }
}
