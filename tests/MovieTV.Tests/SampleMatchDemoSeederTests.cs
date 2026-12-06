using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Tests;

/// <summary>The Development-only Matches demo data: additive, idempotent, labelled, never mixed into real-member matching.</summary>
public class SampleMatchDemoSeederTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    public SampleMatchDemoSeederTests(AppFactory f) => _f = f;

    private static readonly string[] DemoNames = SampleMatchDemoData.Members.Select(m => m.UserName).ToArray();

    private async Task<(int Members, int Ratings)> Seed()
    {
        using var scope = _f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<SampleMatchDemoSeeder>().SeedAsync();
    }

    [Fact]
    public async Task Running_it_twice_adds_nothing_the_second_time()
    {
        using var fresh = new AppFactory();             // its own database, so other tests in this class cannot have seeded it first
        async Task<(int Members, int Ratings)> Run()
        {
            using var scope = fresh.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<SampleMatchDemoSeeder>().SeedAsync();
        }
        var first = await Run();
        Assert.Equal(SampleMatchDemoData.Members.Count, first.Members);
        Assert.Equal(SampleMatchDemoData.Ratings.Count, first.Ratings);
        Assert.Equal((0, 0), await Run());
        using var db = MatchingKit.Db(fresh);
        Assert.Equal(SampleMatchDemoData.Members.Count, await db.Users.CountAsync(u => DemoNames.Contains(u.UserName!)));
        Assert.Equal(SampleMatchDemoData.Ratings.Count, await db.Ratings.CountAsync(r => r.User!.IsSample && DemoNames.Contains(r.User.UserName!)));
    }

    [Fact]
    public async Task The_normal_start_up_in_Testing_does_not_add_the_demo_data()
    {
        using var fresh = new AppFactory();
        using var db = MatchingKit.Db(fresh);            // starting the app seeds the demo accounts; the Matches demo data is Development only
        Assert.Equal(0, await db.Users.CountAsync(u => DemoNames.Contains(u.UserName!)));
    }

    [Fact]
    public async Task Everything_it_adds_is_labelled_sample_cannot_sign_in_and_has_no_password()
    {
        await Seed();
        using var db = MatchingKit.Db(_f);
        var users = await db.Users.Where(u => DemoNames.Contains(u.UserName!)).ToListAsync();
        Assert.Equal(DemoNames.Length, users.Count);
        Assert.All(users, u =>
        {
            Assert.True(u.IsSample);
            Assert.Null(u.PasswordHash);
            Assert.Equal(DateTimeOffset.MaxValue, u.LockoutEnd);
            Assert.Contains("(Sample)", u.DisplayName);
            Assert.Contains("SAMPLE", u.Bio);
        });
        Assert.True(await db.Ratings.Where(r => DemoNames.Contains(r.User!.UserName!)).AllAsync(r => r.IsSample));
    }

    [Fact]
    public async Task It_never_changes_or_removes_existing_rows_and_never_adds_ratings_for_a_real_member()
    {
        var real = MatchingKit.Uniq("smd_real");
        var realId = await MatchingKit.AddMember(_f, real, true, true, false, MatchingKit.Tv(1396, 3.5), MatchingKit.Tv(2316, 4.5), MatchingKit.Tv(69740, 4));
        using (var db = MatchingKit.Db(_f)) { var u = await db.Users.SingleAsync(x => x.Id == realId); u.Bio = "keep me"; await db.SaveChangesAsync(); }
        int realBefore; using (var db = MatchingKit.Db(_f)) realBefore = await db.Ratings.CountAsync(r => !r.IsSample);

        await Seed();

        using var db3 = MatchingKit.Db(_f);
        Assert.Equal(realBefore, await db3.Ratings.CountAsync(r => !r.IsSample));
        Assert.Equal("keep me", (await db3.Users.SingleAsync(x => x.Id == realId)).Bio);
        var mine = (await db3.Ratings.Where(r => r.UserId == realId).ToListAsync()).ToDictionary(r => r.TmdbId, r => r.Stars);
        Assert.Equal(3, mine.Count);
        Assert.Equal(3.5, mine[1396]); Assert.Equal(4.5, mine[2316]); Assert.Equal(4.0, mine[69740]);
    }

    [Fact]
    public async Task A_member_who_rates_three_or_more_of_its_titles_sees_labelled_demo_matches_and_real_members_stay_separate()
    {
        await Seed();
        var otherReal = MatchingKit.Uniq("smd_other");
        await MatchingKit.AddMember(_f, otherReal, true, true, false, MatchingKit.Tv(1396, 4), MatchingKit.Tv(2316, 4), MatchingKit.Tv(69740, 4));
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("smdv"), true, true, MatchingKit.Tv(1396, 4), MatchingKit.Tv(2316, 4.5), MatchingKit.Tv(69740, 3.5), MatchingKit.Tv(4057, 4));

        var json = await MatchingKit.List(c);
        var demo = MatchingKit.Names(json.GetProperty("demo").GetProperty("matches"));
        Assert.True(demo.Length >= 3, "expected several demo matches");
        Assert.All(demo, n => Assert.Contains(n, DemoNames));
        Assert.All(json.GetProperty("demo").GetProperty("matches").EnumerateArray(), x => { Assert.True(x.GetProperty("isSample").GetBoolean()); Assert.True(x.GetProperty("percent").GetInt32() is >= 0 and <= 100); });
        var real = MatchingKit.Names(json.GetProperty("matches"));
        Assert.Contains(otherReal, real);
        Assert.All(real, n => Assert.DoesNotContain(n, DemoNames));
    }

    [Fact]
    public async Task A_member_who_has_not_opted_in_still_sees_no_matches_even_with_demo_data_present()
    {
        await Seed();
        var (c, _) = await MatchingKit.Viewer(_f, MatchingKit.Uniq("smdn"), true, false, MatchingKit.Tv(1396, 4), MatchingKit.Tv(2316, 4.5), MatchingKit.Tv(69740, 3.5));
        var json = await MatchingKit.List(c);
        Assert.False(json.GetProperty("viewerEligible").GetBoolean());
        Assert.Equal(0, json.GetProperty("demo").GetProperty("matches").GetArrayLength());
    }
}
