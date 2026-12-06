using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data;

namespace MovieTV.Tests;

/// <summary>The labelled fictional characters can be followed. Nothing else about sample members changes.</summary>
public class FictionalFollowTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    private readonly FeedKit _k;
    public FictionalFollowTests(AppFactory f) { _f = f; _k = new FeedKit(f); }

    private static string Character => FictionalCharacterData.Members[0].UserName;
    private static List<JsonElement> Items(JsonElement e, string name) => e.GetProperty(name).EnumerateArray().ToList();

    [Fact]
    public async Task A_member_can_follow_and_unfollow_a_fictional_character_and_sees_its_sample_activity()
    {
        var (c, viewer) = await _k.ViewerAsync("ff_member");
        var page = await c.GetStringAsync("/u/" + Character);
        Assert.Contains("id=\"follow-btn\"", page);
        Assert.Contains("You can follow this character; it cannot be messaged.", page);
        Assert.Contains("Sample / Fictional", page);

        var follow = await FeedKit.Follow(c, Character);
        Assert.Equal(HttpStatusCode.OK, follow.StatusCode);
        Assert.Contains("data-following=\"1\"", await c.GetStringAsync("/u/" + Character));

        var feed = await FeedKit.FeedAsync(c);
        var rows = Items(feed, "characters");
        Assert.NotEmpty(rows);
        Assert.All(rows, r => { Assert.Equal(Character, r.GetProperty("actorUserName").GetString()); Assert.True(r.GetProperty("isSample").GetBoolean()); Assert.False(r.GetProperty("canLike").GetBoolean()); });
        Assert.Empty(Items(feed, "items")); Assert.Equal(0, feed.GetProperty("total").GetInt32());          // never in the real feed
        Assert.Equal(0, feed.GetProperty("followingCount").GetInt32());
        Assert.Contains("data-following=\"0\"", (await c.GetStringAsync("/u/ff_member")));                  // sanity: own profile unaffected
        Assert.Contains("id=\"pp-following-count\">1<", await c.GetStringAsync("/u/ff_member"));            // the followed character counts in the member's own Following number (owner's decision, 2026-12-06)
        Assert.Contains(Character, await c.GetStringAsync("/u/ff_member/following"));                       // and is listed in the main Following list, labelled Sample

        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Unfollow(c, Character)).StatusCode);
        Assert.Empty(Items(await FeedKit.FeedAsync(c), "characters"));
    }

    [Fact]
    public async Task The_members_page_offers_follow_for_characters_only()
    {
        var (c, _) = await _k.ViewerAsync("ff_browser");
        var html = await c.GetStringAsync("/Members");
        var demo = html[html.IndexOf("id=\"mem-demo\"", StringComparison.Ordinal)..];
        foreach (var m in FictionalCharacterData.Members) Assert.Contains($"data-username=\"{m.UserName}\"", demo);
        foreach (var m in SampleCommunityData.Members) Assert.DoesNotContain($"data-username=\"{m.UserName}\"", demo);
    }

    [Fact]
    public async Task Other_sample_members_stay_unfollowable_and_a_character_can_never_be_messaged()
    {
        var (c, _) = await _k.ViewerAsync("ff_limits");
        var other = SampleCommunityData.Members[0].UserName;
        Assert.Equal(HttpStatusCode.NotFound, (await FeedKit.Follow(c, other)).StatusCode);
        Assert.DoesNotContain("id=\"follow-btn\"", await c.GetStringAsync("/u/" + other));
        Assert.Equal(HttpStatusCode.OK, (await FeedKit.Follow(c, Character)).StatusCode);
        var contacts = await c.GetStringAsync("/api/messages/contacts");
        var contact = JsonDocument.Parse(contacts).RootElement.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("userName").GetString() == Character);
        Assert.False(contact.GetProperty("canMessage").GetBoolean());
        Assert.DoesNotContain("data-profile-message", await c.GetStringAsync("/u/" + Character));
    }
}
