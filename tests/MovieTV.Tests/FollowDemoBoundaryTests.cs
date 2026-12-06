using System.Net;
using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;

namespace MovieTV.Tests;

/// <summary>
/// The demo/real boundary for follow and unfollow, in BOTH directions. A demo identity is a sample account (IsSample) that can be signed
/// in. Here a normal login is turned into a sample account after registering, which gives the same situation: a signed-in sample actor.
/// </summary>
public class FollowDemoBoundaryTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    private readonly MembersKit _k;
    public FollowDemoBoundaryTests(AppFactory f) { _f = f; _k = new MembersKit(f); }

    private async Task MakeSampleAsync(string name)
    {
        using var db = _k.NewDb();
        await db.Users.Where(u => u.UserName == name).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsSample, true));
    }

    [Fact]
    public async Task A_sample_actor_cannot_follow_a_real_member_and_nothing_is_created()
    {
        var demo = await _k.MemberAsync("dbf_demo1", true); await MakeSampleAsync("dbf_demo1");
        await _k.MemberAsync("dbf_real1", true);

        var res = await MembersKit.Follow(demo, "dbf_real1");
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);                                  // a plain, explicit refusal for a demo account
        Assert.Equal(0, await _k.RowCount(await _k.IdOf("dbf_demo1"), await _k.IdOf("dbf_real1")));

        var count = (await MembersKit.Json(_f.NewClient(), "/api/follow/dbf_real1/followers")).GetProperty("total").GetInt32();
        Assert.Equal(0, count);                                                                  // and the real member gained no follower
    }

    [Fact]
    public async Task A_real_member_cannot_follow_a_sample_member_the_other_direction()
    {
        var real = await _k.MemberAsync("dbf_real2", true);
        await _k.AddUserAsync("dbf_demo2", isPublic: true, isSample: true);

        Assert.Equal(HttpStatusCode.NotFound, (await MembersKit.Follow(real, "dbf_demo2")).StatusCode);
        Assert.Equal(0, await _k.RowCount(await _k.IdOf("dbf_real2"), await _k.IdOf("dbf_demo2")));
    }

    [Fact]
    public async Task A_sample_actor_cannot_unfollow_either_and_a_stale_row_is_left_alone()
    {
        var demo = await _k.MemberAsync("dbf_demo3", true); await MakeSampleAsync("dbf_demo3");
        await _k.MemberAsync("dbf_real3", true);
        await _k.AddFollowAsync(await _k.IdOf("dbf_demo3"), await _k.IdOf("dbf_real3"));         // legacy row written outside the API

        Assert.Equal(HttpStatusCode.Forbidden, (await MembersKit.Unfollow(demo, "dbf_real3")).StatusCode);
        Assert.Equal(1, await _k.RowCount(await _k.IdOf("dbf_demo3"), await _k.IdOf("dbf_real3")));
    }

    [Fact]
    public async Task A_sample_follow_row_never_appears_among_a_real_members_followers_and_never_raises_the_count()
    {
        await _k.MemberAsync("dbf_real4", true);
        await _k.AddUserAsync("dbf_demo4", isPublic: true, isSample: true);
        await _k.AddFollowAsync(await _k.IdOf("dbf_demo4"), await _k.IdOf("dbf_real4"));         // a stale row the API would no longer create

        var real = await MembersKit.Json(_f.NewClient(), "/api/follow/dbf_real4/followers");
        Assert.Equal(0, real.GetProperty("total").GetInt32());
        Assert.Equal(0, real.GetProperty("items").GetArrayLength());
        var demoGroup = await MembersKit.Json(_f.NewClient(), "/api/follow/dbf_real4/followers/demo");      // it is only in the separate demo group
        Assert.Equal(1, demoGroup.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task A_real_member_still_follows_and_unfollows_a_public_real_member_as_before()
    {
        var a = await _k.MemberAsync("dbf_real5a", true);
        await _k.MemberAsync("dbf_real5b", true);
        Assert.Equal(HttpStatusCode.OK, (await MembersKit.Follow(a, "dbf_real5b")).StatusCode);
        Assert.Equal(1, await _k.RowCount(await _k.IdOf("dbf_real5a"), await _k.IdOf("dbf_real5b")));
        Assert.Equal(HttpStatusCode.OK, (await MembersKit.Unfollow(a, "dbf_real5b")).StatusCode);
        Assert.Equal(0, await _k.RowCount(await _k.IdOf("dbf_real5a"), await _k.IdOf("dbf_real5b")));
    }
}
