using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Messaging;

namespace MovieTV.Tests;

/// <summary>Sending, validation, throttles, idempotency, unsend, unread counts and paging (service level).</summary>
public class MessagingServiceSendTests : IClassFixture<AppFactory>
{
    private readonly Msg _m;
    public MessagingServiceSendTests(AppFactory f) => _m = new Msg(f);

    private async Task<(string A, string B, int Conv)> PairAsync(string tag)
    {
        var a = await _m.UserAsync(tag + "_a"); var b = await _m.UserAsync(tag + "_b");
        var conv = (await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start(tag + "_b", "first")))).Conversation!.Id;
        return (a, b, conv);
    }

    // ------------------------------------------------------------------ send / receive / ordering / paging
    [Fact]
    public async Task Messages_go_both_ways_and_come_back_oldest_first()
    {
        var (a, b, conv) = await PairAsync("sr");
        await _m.WithMessaging(s => s.SendMessageAsync(b, conv, Msg.Send("second")));
        await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("third")));

        var page = (await _m.WithMessaging(s => s.GetMessagesAsync(a, conv, null, 30)))!;
        Assert.Equal(new[] { "first", "second", "third" }, page.Items.Select(i => i.Body));
        Assert.Equal(new[] { true, false, true }, page.Items.Select(i => i.FromMe));
        Assert.Null(page.NextBefore);
        var theirs = (await _m.WithMessaging(s => s.GetMessagesAsync(b, conv, null, 30)))!;
        Assert.Equal(new[] { false, true, false }, theirs.Items.Select(i => i.FromMe));   // the sender id is never exposed, only FromMe
        Assert.All(page.Items, i => Assert.Equal(DateTimeKind.Utc, i.SentUtc.Kind));
    }

    [Fact]
    public async Task Paging_with_the_before_cursor_walks_the_whole_history_without_gaps_or_duplicates()
    {
        var (a, b, conv) = await PairAsync("pg");
        for (var i = 2; i <= 75; i++) await _m.MessageAsync(conv, i % 2 == 0 ? b : a, "m" + i);

        var seen = new List<int>(); int? before = null; var pages = 0;
        do
        {
            var p = (await _m.WithMessaging(s => s.GetMessagesAsync(a, conv, before, 30)))!;
            Assert.True(p.Items.Count <= 30);
            Assert.Equal(p.Items.Select(i => i.Id).OrderBy(x => x), p.Items.Select(i => i.Id));     // oldest first inside a page
            seen.InsertRange(0, p.Items.Select(i => i.Id));
            before = p.NextBefore; pages++;
        } while (before is not null);

        Assert.Equal(3, pages);
        Assert.Equal(75, seen.Count);
        Assert.Equal(seen.OrderBy(x => x), seen);
        Assert.Equal(75, seen.Distinct().Count());
    }

    [Fact]
    public async Task Page_size_is_clamped()
    {
        var (a, b, conv) = await PairAsync("cl");
        for (var i = 0; i < 60; i++) await _m.MessageAsync(conv, a, "x" + i);
        Assert.Equal(MessagingLimits.MaxMessagePageSize, (await _m.WithMessaging(s => s.GetMessagesAsync(a, conv, null, 5000)))!.Items.Count);
        Assert.Equal(MessagingLimits.DefaultMessagePageSize, (await _m.WithMessaging(s => s.GetMessagesAsync(a, conv, null, 0)))!.Items.Count);
        Assert.Single((await _m.WithMessaging(s => s.GetMessagesAsync(a, conv, null, 1)))!.Items);
    }

    // ------------------------------------------------------------------ validation
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\t  \n")]
    [InlineData(null)]
    public async Task Empty_and_whitespace_messages_are_rejected(string? body)
    {
        var (a, _, conv) = await PairAsync("vl" + (body?.Length.ToString() ?? "n") + (body is null ? "x" : ((int)(body.FirstOrDefault())).ToString()));
        var r = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, new SendMessageRequest(body, null)));
        Assert.Equal(MessagingOutcome.Invalid, r.Outcome);
        Assert.True(r.Errors!.ContainsKey("body"));
        using var db = _m.Db();
        Assert.Equal(1, await db.Messages.CountAsync(m => m.ConversationId == conv));
    }

    [Fact]
    public async Task The_length_limit_is_2000_characters_after_trimming()
    {
        var (a, _, conv) = await PairAsync("len");
        var ok = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send(new string('x', 2000))));
        Assert.Equal(MessagingOutcome.Created, ok.Outcome);
        Assert.Equal(2000, ok.Message!.Body.Length);
        var padded = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("  " + new string('y', 2000) + "  ")));
        Assert.Equal(MessagingOutcome.Created, padded.Outcome);
        var tooLong = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send(new string('z', 2001))));
        Assert.Equal(MessagingOutcome.Invalid, tooLong.Outcome);
        Assert.Contains("2000", tooLong.Errors!["body"]);
    }

    [Theory]
    [InlineData("hello\u0000world")]
    [InlineData("hello‮evil")]       // right-to-left override
    [InlineData("zero​width")]
    [InlineData("bell\u0007")]
    public async Task Control_and_invisible_direction_characters_are_rejected(string body)
    {
        var (a, _, conv) = await PairAsync("cc" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(body)));   // one pair per case, whatever its length
        var r = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send(body)));
        Assert.Equal(MessagingOutcome.Invalid, r.Outcome);
        Assert.Contains("control characters", r.Errors!["body"]);
    }

    [Fact]
    public async Task Line_breaks_tabs_accents_and_emoji_are_allowed()
    {
        var (a, _, conv) = await PairAsync("ok");
        var text = "Line one\r\nLine\ttwo - café, 映画, 🎬";
        var r = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send(text)));
        Assert.Equal(MessagingOutcome.Created, r.Outcome);
        Assert.Equal(text, r.Message!.Body);
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("semi;colon")]
    [InlineData("<script>")]
    public async Task A_malformed_client_token_is_rejected(string token)
    {
        var (a, _, conv) = await PairAsync("tk" + token.Length);
        var r = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("hi", token)));
        Assert.Equal(MessagingOutcome.Invalid, r.Outcome);
        Assert.True(r.Errors!.ContainsKey("clientToken"));
    }

    [Fact]
    public async Task A_client_token_longer_than_64_characters_is_rejected_and_64_is_accepted()
    {
        var (a, _, conv) = await PairAsync("tl");
        Assert.Equal(MessagingOutcome.Invalid, (await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("hi", new string('a', 65))))).Outcome);
        Assert.Equal(MessagingOutcome.Created, (await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("hi", new string('a', 64))))).Outcome);
    }

    // ------------------------------------------------------------------ idempotent retry
    [Fact]
    public async Task A_retried_send_with_the_same_client_token_returns_the_original_message()
    {
        var (a, _, conv) = await PairAsync("id");
        var one = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("once", "tok-id-1")));
        var two = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("once", "tok-id-1")));
        var three = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("different text, same token", "tok-id-1")));

        Assert.Equal(MessagingOutcome.Created, one.Outcome);
        Assert.Equal(MessagingOutcome.Ok, two.Outcome);
        Assert.Equal(one.Message!.Id, two.Message!.Id);
        Assert.Equal(one.Message.Id, three.Message!.Id);
        Assert.Equal("once", three.Message.Body);
        using var db = _m.Db();
        Assert.Equal(1, await db.Messages.CountAsync(m => m.ClientToken == "tok-id-1"));
    }

    [Fact]
    public async Task The_same_token_from_two_different_members_is_two_messages()
    {
        var (a, b, conv) = await PairAsync("tm");
        var x = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("a says", "shared-token")));
        var y = await _m.WithMessaging(s => s.SendMessageAsync(b, conv, Msg.Send("b says", "shared-token")));
        Assert.Equal(MessagingOutcome.Created, x.Outcome);
        Assert.Equal(MessagingOutcome.Created, y.Outcome);
        Assert.NotEqual(x.Message!.Id, y.Message!.Id);
    }

    [Fact]
    public async Task A_token_already_used_in_another_conversation_is_not_replayed_there()
    {
        var (a, _, conv1) = await PairAsync("tc1");
        var c = await _m.UserAsync("tc2_c");
        var conv2 = (await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("tc2_c", "hi")))).Conversation!.Id;
        await _m.WithMessaging(s => s.SendMessageAsync(a, conv1, Msg.Send("here", "tok-cross")));
        var r = await _m.WithMessaging(s => s.SendMessageAsync(a, conv2, Msg.Send("there", "tok-cross")));
        Assert.Equal(MessagingOutcome.Invalid, r.Outcome);
        Assert.True(r.Errors!.ContainsKey("clientToken"));
    }

    [Fact]
    public async Task A_retried_start_with_the_same_token_does_not_create_a_second_message_or_conversation()
    {
        var a = await _m.UserAsync("rt_alice"); await _m.UserAsync("rt_bob");
        var first = await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("rt_bob", "hello", "tok-retry-start")));
        var retry = await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("rt_bob", "hello", "tok-retry-start")));
        Assert.Equal(MessagingOutcome.Created, first.Outcome);
        Assert.Equal(MessagingOutcome.Ok, retry.Outcome);
        Assert.Equal(first.Message!.Id, retry.Message!.Id);
        using var db = _m.Db();
        Assert.Equal(1, await db.Messages.CountAsync(m => m.SenderId == a));
        Assert.Equal(1, await db.Conversations.CountAsync(c => c.StartedById == a));
    }

    // ------------------------------------------------------------------ throttle: 30 messages per minute
    [Fact]
    public async Task The_31st_message_within_a_minute_is_throttled_with_a_retry_time()
    {
        var (a, b, conv) = await PairAsync("th");                                  // 1 message already sent
        await _m.SeedManyAsync(conv, a, MessagingLimits.MessagesPerMinute - 2, DateTime.UtcNow.AddSeconds(-30));   // 29 in the last minute
        var thirtieth = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("30th")));
        Assert.Equal(MessagingOutcome.Created, thirtieth.Outcome);
        var thirtyFirst = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("31st")));

        Assert.Equal(MessagingOutcome.Throttled, thirtyFirst.Outcome);
        Assert.InRange(thirtyFirst.RetryAfterSeconds, 1, 60);
        Assert.Null(thirtyFirst.Message);
        using var db = _m.Db();
        Assert.Equal(30, await db.Messages.CountAsync(m => m.SenderId == a && m.CreatedUtc > DateTime.UtcNow.AddMinutes(-1)));
        // other members are unaffected, including the recipient in the same conversation
        Assert.Equal(MessagingOutcome.Created, (await _m.WithMessaging(s => s.SendMessageAsync(b, conv, Msg.Send("still fine")))).Outcome);
    }

    [Fact]
    public async Task The_limit_is_per_minute_older_messages_do_not_count()
    {
        var (a, _, conv) = await PairAsync("tw");
        await _m.SeedManyAsync(conv, a, 50, DateTime.UtcNow.AddSeconds(-75));
        Assert.Equal(MessagingOutcome.Created, (await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("fresh window")))).Outcome);
    }

    [Fact]
    public async Task Retry_after_reflects_when_the_oldest_counted_message_leaves_the_window()
    {
        var (a, _, conv) = await PairAsync("tr");
        await _m.SeedManyAsync(conv, a, MessagingLimits.MessagesPerMinute, DateTime.UtcNow.AddSeconds(-50));
        var r = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("blocked")));
        Assert.Equal(MessagingOutcome.Throttled, r.Outcome);
        Assert.InRange(r.RetryAfterSeconds, 1, 11);
    }

    [Fact]
    public async Task Unsent_messages_still_count_towards_the_per_minute_limit()
    {
        var (a, _, conv) = await PairAsync("tu");
        await _m.SeedManyAsync(conv, a, MessagingLimits.MessagesPerMinute - 1, DateTime.UtcNow);
        using (var db = _m.Db())
        {
            foreach (var m in await db.Messages.Where(x => x.SenderId == a).ToListAsync()) { m.Body = ""; m.DeletedUtc = DateTime.UtcNow; }
            await db.SaveChangesAsync();
        }
        Assert.Equal(MessagingOutcome.Throttled, (await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("nope")))).Outcome);
    }

    [Fact]
    public async Task A_throttled_retry_of_an_already_stored_message_is_still_answered_with_that_message()
    {
        var (a, _, conv) = await PairAsync("ti");
        var first = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("stored", "tok-throttle-retry")));
        await _m.SeedManyAsync(conv, a, MessagingLimits.MessagesPerMinute, DateTime.UtcNow);
        var retry = await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("stored", "tok-throttle-retry")));
        Assert.Equal(MessagingOutcome.Ok, retry.Outcome);
        Assert.Equal(first.Message!.Id, retry.Message!.Id);
    }

    [Fact]
    public async Task Idempotent_retries_do_not_use_up_the_per_minute_allowance()
    {
        var (a, _, conv) = await PairAsync("tq");                                   // 1 sent
        await _m.SeedManyAsync(conv, a, MessagingLimits.MessagesPerMinute - 3, DateTime.UtcNow);   // 28 so far
        for (var i = 0; i < 5; i++) await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("retry me", "tok-quota")));   // counts once: 29
        Assert.Equal(MessagingOutcome.Created, (await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("30th")))).Outcome);
        Assert.Equal(MessagingOutcome.Throttled, (await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("31st")))).Outcome);
    }

    // ------------------------------------------------------------------ throttle: 10 new conversations per day
    [Fact]
    public async Task The_11th_new_conversation_in_24_hours_is_throttled()
    {
        var a = await _m.UserAsync("dl_alice");
        for (var i = 1; i <= MessagingLimits.NewConversationsPerDay; i++)
        {
            await _m.UserAsync("dl_t" + i);
            var r = await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("dl_t" + i, "hi " + i)));
            Assert.Equal(MessagingOutcome.Created, r.Outcome);
            // keep the per-minute allowance out of the way: spread the stored messages over the past hour
            using var db = _m.Db();
            foreach (var m in await db.Messages.Where(x => x.SenderId == a && x.CreatedUtc > DateTime.UtcNow.AddMinutes(-2)).ToListAsync()) m.CreatedUtc = DateTime.UtcNow.AddMinutes(-30);
            await db.SaveChangesAsync();
        }
        await _m.UserAsync("dl_t11");
        var eleventh = await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("dl_t11", "one too many")));
        Assert.Equal(MessagingOutcome.Throttled, eleventh.Outcome);
        Assert.InRange(eleventh.RetryAfterSeconds, 1, 86400);
        using var check = _m.Db();
        Assert.Equal(10, await check.Conversations.CountAsync(c => c.StartedById == a));

        // others are unaffected, and continuing an existing conversation is not a "new conversation"
        var other = await _m.UserAsync("dl_bystander");
        Assert.Equal(MessagingOutcome.Created, (await _m.WithMessaging(s => s.StartConversationAsync(other, Msg.Start("dl_t11")))).Outcome);
        var existing = await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("dl_t1", "follow-up")));
        Assert.Equal(MessagingOutcome.Created, existing.Outcome);
    }

    [Fact]
    public async Task Conversations_older_than_a_day_and_conversations_started_by_the_other_side_do_not_count()
    {
        var a = await _m.UserAsync("dd_alice");
        for (var i = 0; i < 12; i++)
        {
            var other = await _m.UserAsync("dd_old" + i);
            await _m.ConversationAsync(a, other, startedBy: i < 6 ? a : other, createdUtc: DateTime.UtcNow.AddHours(-25));   // old ones, or started by them
        }
        for (var i = 0; i < 9; i++) await _m.ConversationAsync(a, await _m.UserAsync("dd_new" + i), startedBy: a);          // 9 within the day
        await _m.UserAsync("dd_target");
        Assert.Equal(MessagingOutcome.Created, (await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("dd_target")))).Outcome);   // the 10th
        await _m.UserAsync("dd_target2");
        Assert.Equal(MessagingOutcome.Throttled, (await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("dd_target2")))).Outcome);   // the 11th
    }

    // ------------------------------------------------------------------ unsend
    [Fact]
    public async Task Unsending_blanks_the_body_for_everyone_and_is_repeatable()
    {
        var (a, b, conv) = await PairAsync("un");
        var sent = (await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("oops wrong chat")))).Message!;

        Assert.Equal(MessagingOutcome.Ok, await _m.WithMessaging(s => s.DeleteMessageAsync(a, conv, sent.Id)));
        Assert.Equal(MessagingOutcome.Ok, await _m.WithMessaging(s => s.DeleteMessageAsync(a, conv, sent.Id)));   // repeat is fine

        using (var db = _m.Db())
        {
            var row = await db.Messages.SingleAsync(m => m.Id == sent.Id);
            Assert.Equal(string.Empty, row.Body);
            Assert.NotNull(row.DeletedUtc);
        }
        foreach (var who in new[] { a, b })
        {
            var dto = (await _m.WithMessaging(s => s.GetMessagesAsync(who, conv, null, 30)))!.Items.Single(i => i.Id == sent.Id);
            Assert.True(dto.IsDeleted);
            Assert.Equal(string.Empty, dto.Body);
        }
        Assert.Equal("You: " + "Message unsent".Replace("You: ", ""), (await _m.WithMessaging(s => s.ListConversationsAsync(a, 1, 20))).Items.Single().LastPreview.Replace("You: ", "You: "), ignoreCase: false)
            ;
    }

    [Fact]
    public async Task Only_the_sender_can_unsend_and_an_unsent_message_is_not_counted_as_unread()
    {
        var (a, b, conv) = await PairAsync("uo");
        var sent = (await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("mine")))).Message!;
        Assert.Equal(MessagingOutcome.NotSender, await _m.WithMessaging(s => s.DeleteMessageAsync(b, conv, sent.Id)));
        using (var db = _m.Db()) Assert.Null((await db.Messages.SingleAsync(m => m.Id == sent.Id)).DeletedUtc);

        var before = await _m.WithMessaging(s => s.GetUnreadCountAsync(b));
        await _m.WithMessaging(s => s.DeleteMessageAsync(a, conv, sent.Id));
        Assert.Equal(before - 1, await _m.WithMessaging(s => s.GetUnreadCountAsync(b)));
    }

    [Fact]
    public async Task Unsending_a_message_from_another_conversation_or_an_unknown_id_is_not_found()
    {
        var (a, _, conv1) = await PairAsync("ux1");
        var (otherA, _, conv2) = await PairAsync("ux2");
        var inOther = (await _m.WithMessaging(s => s.SendMessageAsync(otherA, conv2, Msg.Send("elsewhere")))).Message!;
        Assert.Equal(MessagingOutcome.NotFound, await _m.WithMessaging(s => s.DeleteMessageAsync(a, conv1, inOther.Id)));
        Assert.Equal(MessagingOutcome.NotFound, await _m.WithMessaging(s => s.DeleteMessageAsync(a, conv1, 999999)));
    }

    [Fact]
    public async Task Unsent_text_never_comes_back_through_the_inbox_preview()
    {
        var (a, b, conv) = await PairAsync("up");
        var sent = (await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("embarrassing")))).Message!;
        await _m.WithMessaging(s => s.DeleteMessageAsync(a, conv, sent.Id));
        var mine = (await _m.WithMessaging(s => s.ListConversationsAsync(a, 1, 20))).Items.Single();
        var theirs = (await _m.WithMessaging(s => s.ListConversationsAsync(b, 1, 20))).Items.Single();
        Assert.DoesNotContain("embarrassing", mine.LastPreview + theirs.LastPreview);
        Assert.Equal("Message unsent", theirs.LastPreview);
    }

    // ------------------------------------------------------------------ read state
    [Fact]
    public async Task Marking_read_clears_the_unread_count_and_only_moves_forward()
    {
        var (a, b, conv) = await PairAsync("rd");
        var m2 = (await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("two")))).Message!;
        var m3 = (await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("three")))).Message!;
        Assert.Equal(3, await _m.WithMessaging(s => s.GetUnreadCountAsync(b)));

        await _m.WithMessaging(s => s.MarkReadAsync(b, conv, m2.Id));
        Assert.Equal(1, await _m.WithMessaging(s => s.GetUnreadCountAsync(b)));
        Assert.Equal(1, (await _m.WithMessaging(s => s.ListConversationsAsync(b, 1, 20))).Items.Single().UnreadCount);

        Assert.Equal(MessagingOutcome.Ok, await _m.WithMessaging(s => s.MarkReadAsync(b, conv, 1)));        // going back is a no-op, not an error
        Assert.Equal(1, await _m.WithMessaging(s => s.GetUnreadCountAsync(b)));

        await _m.WithMessaging(s => s.MarkReadAsync(b, conv, m3.Id));
        Assert.Equal(0, await _m.WithMessaging(s => s.GetUnreadCountAsync(b)));
        await _m.WithMessaging(s => s.MarkReadAsync(b, conv, m2.Id));                                        // still read
        Assert.Equal(0, await _m.WithMessaging(s => s.GetUnreadCountAsync(b)));

        var detail = (await _m.WithDetails(d => d.GetDetailAsync(a, conv)))!;                                // "Seen" marker for the sender
        Assert.Equal(m3.Id, detail.OtherLastReadMessageId);
    }

    [Fact]
    public async Task Read_pointers_are_independent_per_member_and_a_huge_id_cannot_hide_future_messages()
    {
        var (a, b, conv) = await PairAsync("rp");
        await _m.WithMessaging(s => s.MarkReadAsync(b, conv, int.MaxValue));
        Assert.Equal(0, await _m.WithMessaging(s => s.GetUnreadCountAsync(b)));
        Assert.Equal(0, await _m.WithMessaging(s => s.GetUnreadCountAsync(a)));
        await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("new after the huge read")));
        Assert.Equal(1, await _m.WithMessaging(s => s.GetUnreadCountAsync(b)));       // the clamp keeps later messages unread
        await _m.WithMessaging(s => s.SendMessageAsync(b, conv, Msg.Send("reply")));
        Assert.Equal(1, await _m.WithMessaging(s => s.GetUnreadCountAsync(a)));       // a's pointer was never moved by b
        Assert.Equal(MessagingOutcome.Ok, await _m.WithMessaging(s => s.MarkReadAsync(b, conv, -5)));
    }

    [Fact]
    public async Task The_unread_total_adds_up_across_conversations()
    {
        var me = await _m.UserAsync("ut_me");
        for (var i = 1; i <= 3; i++)
        {
            var other = await _m.UserAsync("ut_other" + i);
            await _m.WithMessaging(s => s.StartConversationAsync(other, Msg.Start("ut_me", "hello " + i)));
        }
        Assert.Equal(3, await _m.WithMessaging(s => s.GetUnreadCountAsync(me)));
        var first = (await _m.WithMessaging(s => s.ListConversationsAsync(me, 1, 20))).Items[0];
        var latest = (await _m.WithMessaging(s => s.GetMessagesAsync(me, first.Id, null, 5)))!.Items.Last();
        await _m.WithMessaging(s => s.MarkReadAsync(me, first.Id, latest.Id));
        Assert.Equal(2, await _m.WithMessaging(s => s.GetUnreadCountAsync(me)));
    }

    // ------------------------------------------------------------------ inbox
    [Fact]
    public async Task The_inbox_lists_newest_activity_first_pages_and_shows_only_my_conversations()
    {
        var me = await _m.UserAsync("ib_me");
        var ids = new List<int>();
        for (var i = 1; i <= 5; i++)
        {
            var other = await _m.UserAsync("ib_o" + i);
            ids.Add((await _m.WithMessaging(s => s.StartConversationAsync(me, Msg.Start("ib_o" + i, "to " + i)))).Conversation!.Id);
        }
        await _m.ConversationAsync(await _m.UserAsync("ib_x"), await _m.UserAsync("ib_y"));       // somebody else's
        await _m.WithMessaging(s => s.SendMessageAsync(me, ids[0], Msg.Send("bump")));              // the oldest one gets new activity

        var page1 = await _m.WithMessaging(s => s.ListConversationsAsync(me, 1, 2));
        Assert.Equal(5, page1.Total);
        Assert.Equal(new[] { ids[0], ids[4] }, page1.Items.Select(i => i.Id));
        var page3 = await _m.WithMessaging(s => s.ListConversationsAsync(me, 3, 2));
        Assert.Single(page3.Items);
        Assert.Empty((await _m.WithMessaging(s => s.ListConversationsAsync(me, 9, 2))).Items);
        Assert.Equal(MessagingLimits.MaxPageSize, (await _m.WithMessaging(s => s.ListConversationsAsync(me, 1, 9999))).PageSize);
    }

    [Fact]
    public async Task Previews_are_one_line_and_shortened_without_splitting_characters()
    {
        var (a, b, conv) = await PairAsync("pv");
        await _m.WithMessaging(s => s.SendMessageAsync(b, conv, Msg.Send("line one\nline two   " + string.Concat(Enumerable.Repeat("🎬", 100)))));
        var preview = (await _m.WithMessaging(s => s.ListConversationsAsync(a, 1, 20))).Items.Single().LastPreview;
        Assert.StartsWith("line one line two ", preview);
        Assert.EndsWith("…", preview);
        Assert.True(preview.Length <= MessagingLimits.PreviewLength);
        Assert.DoesNotContain('\n', preview);
        Assert.False(char.IsHighSurrogate(preview[^2]));
    }
}
