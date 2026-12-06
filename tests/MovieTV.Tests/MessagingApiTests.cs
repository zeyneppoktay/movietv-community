using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;

namespace MovieTV.Tests;

/// <summary>The messaging HTTP layer: sign-in, antiforgery, identity from the cookie, generic 404s, throttling, blocking, reports, the admin-only review, and the pages.</summary>
public class MessagingApiTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _f;
    private readonly Msg _m;
    public MessagingApiTests(AppFactory f) { _f = f; _m = new Msg(f); }

    private static Task<HttpResponseMessage> Post(HttpClient c, string url, object? body = null) => Msg.Json(c, HttpMethod.Post, url, body);
    private static Task<HttpResponseMessage> Del(HttpClient c, string url) => Msg.Json(c, HttpMethod.Delete, url);
    private static string Tok() => Guid.NewGuid().ToString("N");

    /// <summary>a (signed in) started a conversation with b over HTTP; returns both clients and the ids.</summary>
    private async Task<(HttpClient A, HttpClient B, string AId, string BId, int Conv, int Msg1)> StartedAsync(string tag)
    {
        var (a, aId) = await _m.SignedInAsync(tag + "_a"); var (b, bId) = await _m.SignedInAsync(tag + "_b");
        var res = await Post(a, "/api/messages/conversations", Msg.Start(tag + "_b", "hello from a", Tok()));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var j = await Msg.ReadAsync(res);
        return (a, b, aId, bId, j.GetProperty("conversation").GetProperty("id").GetInt32(), j.GetProperty("message").GetProperty("id").GetInt32());
    }

    // ------------------------------------------------------------------ sign-in and antiforgery
    [Theory]
    [InlineData("GET", "/api/messages/conversations")] [InlineData("POST", "/api/messages/conversations")]
    [InlineData("GET", "/api/messages/conversations/1")] [InlineData("GET", "/api/messages/conversations/1/messages")]
    [InlineData("POST", "/api/messages/conversations/1/messages")] [InlineData("POST", "/api/messages/conversations/1/read")]
    [InlineData("DELETE", "/api/messages/conversations/1/messages/1")] [InlineData("GET", "/api/messages/unread-count")]
    [InlineData("GET", "/api/blocks")] [InlineData("POST", "/api/blocks/someone")] [InlineData("DELETE", "/api/blocks/someone")]
    [InlineData("POST", "/api/messages/conversations/1/messages/1/report")]
    [InlineData("GET", "/api/admin/message-reports")] [InlineData("POST", "/api/admin/message-reports/1/resolve")]
    public async Task Anonymous_requests_to_every_messaging_endpoint_are_401(string method, string url)
    {
        var res = await Msg.Json(_f.NewClient(), new HttpMethod(method), url, method == "GET" || method == "DELETE" ? null : new { });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Theory]
    [InlineData("/Messages")] [InlineData("/Messages/1")] [InlineData("/Messages/New/someone")] [InlineData("/AdminReports")]
    public async Task Anonymous_visitors_get_a_login_redirect_from_the_pages_not_the_page(string url)
    {
        var res = await _f.NewClient().GetAsync(url);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("/Account/Login", res.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Unsafe_requests_without_the_antiforgery_header_are_rejected_and_change_nothing()
    {
        var (a, _, _, bId, conv, msg) = await StartedAsync("ap1");
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsJsonAsync("/api/messages/conversations", Msg.Start("ap1_b", "no token"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsJsonAsync($"/api/messages/conversations/{conv}/messages", Msg.Send("no token"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.DeleteAsync($"/api/messages/conversations/{conv}/messages/{msg}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsync("/api/blocks/ap1_b", null)).StatusCode);
        using var db = _m.Db();
        Assert.Equal(1, await db.Messages.CountAsync(m => m.ConversationId == conv));
        Assert.Null((await db.Messages.SingleAsync(m => m.Id == msg)).DeletedUtc);
        Assert.Equal(0, await db.MemberBlocks.CountAsync());
    }

    [Fact]
    public async Task The_acting_member_comes_only_from_the_cookie()
    {
        var (a, aId) = await _m.SignedInAsync("ck1_a"); var (_, bId) = await _m.SignedInAsync("ck1_b");
        var (_, cId) = await _m.SignedInAsync("ck1_c");
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/messages/conversations?senderId=" + cId + "&userId=" + cId);
        req.Headers.Add("RequestVerificationToken", await a.GetTokenAsync("/"));
        req.Headers.Add("X-User-Id", cId);
        req.Content = JsonContent.Create(new { userName = "ck1_b", body = "from the cookie", clientToken = Tok(), senderId = cId, userId = cId });
        Assert.Equal(HttpStatusCode.Created, (await a.SendAsync(req)).StatusCode);
        using var db = _m.Db();
        var msg = await db.Messages.SingleAsync(m => m.Body == "from the cookie");
        Assert.Equal(aId, msg.SenderId);
        Assert.Equal(0, await db.Messages.CountAsync(m => m.SenderId == cId));
    }

    // ------------------------------------------------------------------ the round trip
    [Fact]
    public async Task Start_list_read_reply_and_unsend_work_end_to_end_over_http()
    {
        var (a, b, _, _, conv, msg) = await StartedAsync("rt1");
        Assert.Equal(1, (await Msg.ReadAsync(await b.GetAsync("/api/messages/unread-count"))).GetProperty("unreadCount").GetInt32());
        var inbox = await Msg.ReadAsync(await b.GetAsync("/api/messages/conversations"));
        Assert.Equal(1, inbox.GetProperty("items")[0].GetProperty("unreadCount").GetInt32());

        Assert.Equal(HttpStatusCode.OK, (await Post(b, $"/api/messages/conversations/{conv}/read", new { upToMessageId = msg })).StatusCode);
        Assert.Equal(0, (await Msg.ReadAsync(await b.GetAsync("/api/messages/unread-count"))).GetProperty("unreadCount").GetInt32());

        var reply = await Post(b, $"/api/messages/conversations/{conv}/messages", Msg.Send("reply from b", Tok()));
        Assert.Equal(HttpStatusCode.Created, reply.StatusCode);
        var thread = await Msg.ReadAsync(await a.GetAsync($"/api/messages/conversations/{conv}/messages"));
        Assert.Equal(2, thread.GetProperty("items").GetArrayLength());

        Assert.Equal(HttpStatusCode.Forbidden, (await Del(b, $"/api/messages/conversations/{conv}/messages/{msg}")).StatusCode);     // not b's message
        Assert.Equal(HttpStatusCode.OK, (await Del(a, $"/api/messages/conversations/{conv}/messages/{msg}")).StatusCode);
        var after = await Msg.ReadAsync(await b.GetAsync($"/api/messages/conversations/{conv}/messages"));
        Assert.DoesNotContain("hello from a", after.GetRawText());                                                                    // the text is gone for the recipient too
    }

    [Fact]
    public async Task A_repeated_client_token_returns_the_same_message_and_stores_one()
    {
        var (a, _, _, _, conv, _) = await StartedAsync("rt2");
        var token = Tok();
        var one = await Msg.ReadAsync(await Post(a, $"/api/messages/conversations/{conv}/messages", Msg.Send("once", token)));
        var two = await Msg.ReadAsync(await Post(a, $"/api/messages/conversations/{conv}/messages", Msg.Send("once", token)));
        Assert.Equal(one.GetProperty("message").GetProperty("id").GetInt32(), two.GetProperty("message").GetProperty("id").GetInt32());
        using var db = _m.Db();
        Assert.Equal(1, await db.Messages.CountAsync(m => m.ClientToken == token));
    }

    // ------------------------------------------------------------------ privacy: only the two participants, administrators included
    [Fact]
    public async Task Everyone_else_gets_the_same_generic_404_for_a_conversation_administrators_included()
    {
        var (_, _, _, _, conv, msg) = await StartedAsync("pv2");
        var (outsider, _) = await _m.SignedInAsync("pv2_x");
        var admin = await Community.AdminAsync(_f);
        foreach (var who in new[] { outsider, admin })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await who.GetAsync($"/api/messages/conversations/{conv}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await who.GetAsync($"/api/messages/conversations/{conv}/messages")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Post(who, $"/api/messages/conversations/{conv}/messages", Msg.Send("let me in", Tok()))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Post(who, $"/api/messages/conversations/{conv}/read", new { upToMessageId = msg })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Del(who, $"/api/messages/conversations/{conv}/messages/{msg}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await who.GetAsync($"/Messages/{conv}")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync("/api/messages/conversations/999999")).StatusCode);              // an unknown id answers the same
        using var db = _m.Db();
        Assert.Equal(1, await db.Messages.CountAsync(m => m.ConversationId == conv));
    }

    [Fact]
    public async Task A_private_member_cannot_start_and_unknown_private_and_sample_targets_all_answer_alike()
    {
        var (priv, _) = await _m.SignedInAsync("el1_priv", isPublic: false);
        await _m.SignedInAsync("el1_pub");
        var res = await Post(priv, "/api/messages/conversations", Msg.Start("el1_pub", "hi", Tok()));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);

        var (a, _) = await _m.SignedInAsync("el1_a");
        await _m.UserAsync("el1_hidden", isPublic: false);
        await _m.UserAsync("el1_sample", isPublic: true, isSample: true);
        var bodies = new List<string>();
        foreach (var target in new[] { "el1_nobody", "el1_hidden", "el1_sample" })
        {
            var r = await Post(a, "/api/messages/conversations", Msg.Start(target, "hi", Tok()));
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            bodies.Add(await r.Content.ReadAsStringAsync());
        }
        Assert.Single(bodies.Distinct());                                                                                              // no detail tells them apart
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(a, "/api/messages/conversations", Msg.Start("el1_a", "me", Tok()))).StatusCode);   // yourself
    }

    [Fact]
    public async Task A_demo_or_sample_actor_cannot_start_a_conversation_with_a_real_member()
    {
        var (demo, demoId) = await _m.SignedInAsync("sm1_demo");
        await _m.SignedInAsync("sm1_real");
        using (var db = _m.Db()) await db.Users.Where(u => u.Id == demoId).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsSample, true));
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(demo, "/api/messages/conversations", Msg.Start("sm1_real", "hi", Tok()))).StatusCode);
        using var check = _m.Db();
        Assert.Equal(0, await check.Messages.CountAsync(m => m.SenderId == demoId));
    }

    // ------------------------------------------------------------------ validation and throttling
    [Fact]
    public async Task Invalid_bodies_and_tokens_are_400_with_a_field_message_and_nothing_is_stored()
    {
        var (a, _, _, _, conv, _) = await StartedAsync("vl1");
        foreach (var body in new[] { "", "   ", new string('x', 2001), "bad\0text", "zero​width" })
        {
            var r = await Post(a, $"/api/messages/conversations/{conv}/messages", Msg.Send(body, Tok()));
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Contains("body", (await Msg.ReadAsync(r)).GetProperty("errors").GetRawText());
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(a, $"/api/messages/conversations/{conv}/messages", Msg.Send("fine", "has space"))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Post(a, $"/api/messages/conversations/{conv}/messages", Msg.Send(new string('x', 2000), Tok()))).StatusCode);   // the limit itself is allowed
        using var db = _m.Db();
        Assert.Equal(2, await db.Messages.CountAsync(m => m.ConversationId == conv));
    }

    [Fact]
    public async Task The_31st_message_in_a_minute_is_429_with_a_retry_header_and_a_new_conversation_limit_applies_per_day()
    {
        var (a, _, aId, bId, conv, _) = await StartedAsync("th1");
        await _m.SeedManyAsync(conv, aId, 29, DateTime.UtcNow.AddSeconds(-5));                                                        // 30 in the last minute with the first one
        var blocked = await Post(a, $"/api/messages/conversations/{conv}/messages", Msg.Send("one too many", Tok()));
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.True(blocked.Headers.Contains("Retry-After"));
        Assert.True(int.Parse(blocked.Headers.GetValues("Retry-After").Single()) >= 1);

        var (starter, sId) = await _m.SignedInAsync("th2_s");
        for (var i = 0; i < 10; i++) { var t = await _m.UserAsync($"th2_t{i}"); await _m.ConversationAsync(sId, t, startedBy: sId); }   // ten started today
        await _m.UserAsync("th2_eleventh");
        var eleventh = await Post(starter, "/api/messages/conversations", Msg.Start("th2_eleventh", "one more", Tok()));
        Assert.Equal(HttpStatusCode.TooManyRequests, eleventh.StatusCode);
    }

    // ------------------------------------------------------------------ blocking and reporting over HTTP
    [Fact]
    public async Task Blocking_over_http_is_idempotent_validated_and_stops_sending()
    {
        var (a, b, _, _, conv, _) = await StartedAsync("bl1");
        Assert.Equal(HttpStatusCode.OK, (await Post(b, "/api/blocks/bl1_a")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post(b, "/api/blocks/bl1_a")).StatusCode);                                             // repeat is fine
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(b, "/api/blocks/bl1_b")).StatusCode);                                     // yourself
        Assert.Equal(HttpStatusCode.NotFound, (await Post(b, "/api/blocks/nobody_at_all")).StatusCode);
        Assert.Contains("bl1_a", (await b.GetStringAsync("/api/blocks")));
        Assert.DoesNotContain("bl1_b", await a.GetStringAsync("/api/blocks"));                                                        // a never learns who blocked them
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(a, $"/api/messages/conversations/{conv}/messages", Msg.Send("hello?", Tok()))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Del(b, "/api/blocks/bl1_a")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Post(a, $"/api/messages/conversations/{conv}/messages", Msg.Send("hello again", Tok()))).StatusCode);
    }

    [Fact]
    public async Task Reporting_and_the_admin_review_work_over_http_and_only_admins_may_review()
    {
        var (a, b, _, _, conv, msg) = await StartedAsync("rv1");
        var url = $"/api/messages/conversations/{conv}/messages/{msg}/report";
        Assert.Equal(HttpStatusCode.NotFound, (await Post(a, url, new { reason = "Spam" })).StatusCode);                              // the sender cannot report their own message
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(b, url, new { reason = "Nonsense" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Post(b, url, new { reason = "Harassment", note = "rude" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post(b, url, new { reason = "Harassment" })).StatusCode);                              // repeat: nothing new

        Assert.Equal(HttpStatusCode.Forbidden, (await a.GetAsync("/api/admin/message-reports")).StatusCode);                          // a member is not an admin
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(a, "/api/admin/message-reports/1/resolve", new { outcome = "dismissed" })).StatusCode);
        var admin = await Community.AdminAsync(_f);
        var list = await Msg.ReadAsync(await admin.GetAsync("/api/admin/message-reports?status=open"));
        var row = list.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("reporterUserName").GetString() == "rv1_b");
        Assert.Equal("hello from a", row.GetProperty("snapshotBody").GetString());
        Assert.False(row.TryGetProperty("conversationId", out _));
        Assert.False(row.TryGetProperty("messageId", out _));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/message-reports?status=bogus")).StatusCode);

        var id = row.GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await Post(admin, $"/api/admin/message-reports/{id}/resolve", new { outcome = "actioned", note = "warned" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post(admin, $"/api/admin/message-reports/{id}/resolve", new { outcome = "dismissed" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(admin, "/api/admin/message-reports/999999/resolve", new { outcome = "dismissed" })).StatusCode);
    }

    // ------------------------------------------------------------------ pages, caching, script safety
    [Fact]
    public async Task The_pages_render_for_participants_and_the_admin_page_is_admin_only()
    {
        var (a, b, _, _, conv, _) = await StartedAsync("pg1");
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync("/Messages")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync($"/Messages/{conv}")).StatusCode);
        var existing = await a.GetAsync("/Messages/New/pg1_b");                                                                         // they already talk: straight to that thread
        Assert.Equal(HttpStatusCode.Redirect, existing.StatusCode);
        Assert.Equal($"/Messages/{conv}", existing.Headers.Location!.ToString());
        await _m.SignedInAsync("pg1_fresh");
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync("/Messages/New/pg1_fresh")).StatusCode);                                        // a new pair gets the compose screen
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync("/Messages/New/nobody_at_all")).StatusCode);
        var memberAdminPage = await a.GetAsync("/AdminReports");
        Assert.True(memberAdminPage.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect);                               // a member never sees it
        Assert.Equal(HttpStatusCode.OK, (await (await Community.AdminAsync(_f)).GetAsync("/AdminReports")).StatusCode);
    }

    [Fact]
    public async Task Message_data_is_never_cached_and_the_page_carries_no_message_text()
    {
        var (a, _, _, _, conv, _) = await StartedAsync("ch1");
        foreach (var url in new[] { "/api/messages/conversations", $"/api/messages/conversations/{conv}", $"/api/messages/conversations/{conv}/messages", "/api/messages/unread-count", "/api/blocks" })
            Assert.Contains("no-store", (await a.GetAsync(url)).Headers.CacheControl?.ToString() ?? "");
        var page = await a.GetStringAsync($"/Messages/{conv}");
        Assert.DoesNotContain("hello from a", page);                                                                                   // text arrives by JSON and is written with textContent
    }

    [Fact]
    public async Task Hostile_message_text_is_stored_as_plain_text_and_the_scripts_never_use_innerHTML()
    {
        var (a, _, _, _, conv, _) = await StartedAsync("xs1");
        const string hostile = "<img src=x onerror=alert(1)><script>alert(1)</script>";
        Assert.Equal(HttpStatusCode.Created, (await Post(a, $"/api/messages/conversations/{conv}/messages", Msg.Send(hostile, Tok()))).StatusCode);
        Assert.Contains("onerror", await a.GetStringAsync($"/api/messages/conversations/{conv}/messages"));                           // data is data (JSON-encoded)

        foreach (var js in new[] { "/js/messages.js", "/js/admin-message-reports.js" })
        {
            var code = Regex.Replace(Regex.Replace(await _f.NewClient().GetStringAsync(js), @"/\*.*?\*/", "", RegexOptions.Singleline), @"//[^\n]*", "");
            Assert.DoesNotMatch(@"innerHTML|outerHTML|insertAdjacentHTML|document\.write|eval\(|\bconfirm\(|\balert\(|\bprompt\(", code);   // and no native popup boxes
        }
    }
}
