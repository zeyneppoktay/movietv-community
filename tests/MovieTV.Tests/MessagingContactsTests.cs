using System.Net;
using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;

namespace MovieTV.Tests;

/// <summary>The inbox's "Following" section (who the caller follows, and who can be messaged), plus the exact block fields the conversation API exposes.</summary>
public class MessagingContactsTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    private readonly Msg _m;
    public MessagingContactsTests(AppFactory f) { _f = f; _m = new Msg(f); }

    private async Task FollowAsync(string follower, string followee)
    {
        using var db = _m.Db();
        db.Follows.Add(new Follow { FollowerId = follower, FolloweeId = followee, CreatedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    private Task<MovieTV.Web.Models.Messaging.ContactPage> ContactsAsync(string userId, int page = 1, int pageSize = 20) =>
        _m.WithContacts(s => s.ListAsync(userId, page, pageSize));

    [Fact]
    public async Task Followed_members_are_listed_a_to_z_and_following_never_creates_a_conversation()
    {
        var a = await _m.UserAsync("ct1_a"); var c = await _m.UserAsync("ct1_c"); var b = await _m.UserAsync("ct1_b");
        await FollowAsync(a, c); await FollowAsync(a, b);
        var page = await ContactsAsync(a);
        Assert.Equal(new[] { "ct1_b", "ct1_c" }, page.Items.Select(i => i.UserName));
        Assert.All(page.Items, i => { Assert.True(i.CanMessage); Assert.Null(i.ConversationId); Assert.False(i.IsFictional); });
        Assert.True(page.ViewerCanStart);
        using var db = _m.Db();
        Assert.Equal(0, await db.Conversations.CountAsync(x => x.UserLowId == a || x.UserHighId == a));          // listing someone started nothing
    }

    [Fact]
    public async Task A_pair_that_already_talks_shows_its_conversation_and_is_always_openable()
    {
        var a = await _m.UserAsync("ct2_a"); var b = await _m.UserAsync("ct2_b", isPublic: true);
        await FollowAsync(a, b);
        var conv = await _m.ConversationAsync(a, b);
        await _m.SetPublicAsync("ct2_a", false);                                                                   // the caller went private afterwards
        var item = Assert.Single((await ContactsAsync(a)).Items);
        Assert.Equal(conv, item.ConversationId);
        Assert.True(item.CanMessage);
    }

    [Fact]
    public async Task A_followed_fictional_character_is_listed_with_its_label_but_can_never_be_messaged()
    {
        var a = await _m.UserAsync("ct3_a");
        var character = await _m.UserAsync("ct3_character", isPublic: true, isSample: true);
        await FollowAsync(a, character);                                                                           // a row for a followable character (written directly here)
        var item = Assert.Single((await ContactsAsync(a)).Items);
        Assert.True(item.IsFictional);
        Assert.False(item.CanMessage);
        Assert.Null(item.ConversationId);
    }

    [Fact]
    public async Task A_member_with_a_private_profile_sees_the_list_but_cannot_start_anyone()
    {
        var a = await _m.UserAsync("ct4_a", isPublic: false); var b = await _m.UserAsync("ct4_b");
        await FollowAsync(a, b);
        var page = await ContactsAsync(a);
        Assert.False(page.ViewerCanStart);
        Assert.False(Assert.Single(page.Items).CanMessage);
    }

    [Fact]
    public async Task A_block_in_either_direction_hides_the_member_without_saying_why()
    {
        var a = await _m.UserAsync("ct5_a"); var b = await _m.UserAsync("ct5_b"); var c = await _m.UserAsync("ct5_c"); await _m.UserAsync("ct5_d");
        var d = await _m.IdAsync("ct5_d");
        await FollowAsync(a, b); await FollowAsync(a, c); await FollowAsync(a, d);
        await _m.BlockAsync(a, b);                                                                                 // a blocked b
        await _m.BlockAsync(c, a);                                                                                 // c blocked a
        Assert.Equal(new[] { "ct5_d" }, (await ContactsAsync(a)).Items.Select(i => i.UserName));
    }

    [Fact]
    public async Task A_member_who_turned_private_after_being_followed_is_no_longer_listed()
    {
        var a = await _m.UserAsync("ct6_a"); var b = await _m.UserAsync("ct6_b");
        await FollowAsync(a, b);
        Assert.Single((await ContactsAsync(a)).Items);
        await _m.SetPublicAsync("ct6_b", false);
        Assert.Empty((await ContactsAsync(a)).Items);
    }

    [Fact]
    public async Task Only_the_callers_own_follows_are_listed_and_paging_works()
    {
        var a = await _m.UserAsync("ct7_a"); var other = await _m.UserAsync("ct7_other");
        for (var i = 0; i < 25; i++) { var t = await _m.UserAsync($"ct7_t{i:00}"); await FollowAsync(a, t); }
        var stranger = await _m.UserAsync("ct7_stranger"); await FollowAsync(other, stranger);                   // somebody else's follow
        var p1 = await ContactsAsync(a, 1, 20); var p2 = await ContactsAsync(a, 2, 20);
        Assert.Equal((25, 20, 5), (p1.Total, p1.Items.Count, p2.Items.Count));
        Assert.DoesNotContain(p1.Items.Concat(p2.Items), i => i.UserName == "ct7_stranger");
        Assert.Empty((await ContactsAsync(a, 3, 20)).Items);
        Assert.Equal(20, (await ContactsAsync(a, 1, 0)).PageSize);                                                  // a bad page size falls back to the default
        Assert.Equal(50, (await ContactsAsync(a, 1, 5000)).PageSize);                                               // and is capped
    }

    [Fact]
    public async Task The_contacts_endpoint_needs_sign_in_is_never_cached_and_lists_only_the_callers_follows()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.NewClient().GetAsync("/api/messages/contacts")).StatusCode);
        var (a, aId) = await _m.SignedInAsync("ct8_a"); var (_, bId) = await _m.SignedInAsync("ct8_b"); var (_, cId) = await _m.SignedInAsync("ct8_c");
        await FollowAsync(aId, bId);
        var res = await a.GetAsync("/api/messages/contacts");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("no-store", res.Headers.CacheControl?.ToString() ?? "");
        var json = await Msg.ReadAsync(res);
        Assert.Equal(new[] { "ct8_b" }, json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("userName").GetString()!));
        Assert.True(json.GetProperty("items")[0].GetProperty("canMessage").GetBoolean());
    }

    // ------------------------------------------------------------------ the approved block fields
    [Fact]
    public async Task The_conversation_api_exposes_only_canSend_and_youBlockedThem_and_never_who_blocked_whom()
    {
        var (a, aId) = await _m.SignedInAsync("bf1_a"); var (b, bId) = await _m.SignedInAsync("bf1_b");
        var conv = await _m.ConversationAsync(aId, bId);
        await _m.MessageAsync(conv, aId, "hello");

        var before = await Msg.ReadAsync(await a.GetAsync($"/api/messages/conversations/{conv}"));
        Assert.True(before.GetProperty("canSend").GetBoolean());
        Assert.False(before.GetProperty("youBlockedThem").GetBoolean());

        await _m.BlockAsync(bId, aId);                                                                             // b blocks a
        var seenByA = await Msg.ReadAsync(await a.GetAsync($"/api/messages/conversations/{conv}"));
        var seenByB = await Msg.ReadAsync(await b.GetAsync($"/api/messages/conversations/{conv}"));
        Assert.False(seenByA.GetProperty("canSend").GetBoolean());                                                 // a only learns "unavailable" ...
        Assert.False(seenByA.GetProperty("youBlockedThem").GetBoolean());                                          // ... and that THEY did not block
        Assert.False(seenByB.GetProperty("canSend").GetBoolean());
        Assert.True(seenByB.GetProperty("youBlockedThem").GetBoolean());                                           // b knows they blocked

        foreach (var json in new[] { seenByA, seenByB })
        {
            var names = json.EnumerateObject().Select(p => p.Name).Where(n => n.Contains("lock", StringComparison.OrdinalIgnoreCase) || n.Contains("canSend")).OrderBy(n => n).ToArray();
            Assert.Equal(new[] { "canSend", "youBlockedThem" }, names);                                             // no other block-related field, no "iBlockedThem", no "blockedBy"
        }
        // the message list carries the same two fields and nothing else about blocks
        var list = await Msg.ReadAsync(await a.GetAsync($"/api/messages/conversations/{conv}/messages"));
        Assert.Equal(new[] { "canSend", "youBlockedThem" }, list.EnumerateObject().Select(p => p.Name).Where(n => n.Contains("lock") || n == "canSend").OrderBy(n => n).ToArray());
    }
}
