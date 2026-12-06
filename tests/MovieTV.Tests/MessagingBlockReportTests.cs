using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Models.Messaging;

namespace MovieTV.Tests;

/// <summary>Blocking, reporting and the administrator's report review, at service level (a throwaway SQLite database, no HTTP).</summary>
public class MessagingBlockReportTests : IClassFixture<AppFactory>
{
    private readonly Msg _m;
    public MessagingBlockReportTests(AppFactory f) => _m = new Msg(f);

    /// <summary>Two public members who already talk: a sent one message to b.</summary>
    private async Task<(string A, string B, int Conv, int FirstMessage)> TalkingAsync(string tag)
    {
        var a = await _m.UserAsync(tag + "_a"); var b = await _m.UserAsync(tag + "_b");
        var conv = await _m.ConversationAsync(a, b);
        var msg = await _m.MessageAsync(conv, a, "first message from a");
        return (a, b, conv, msg);
    }

    // ------------------------------------------------------------------ blocking
    [Fact]
    public async Task Blocking_and_unblocking_are_idempotent()
    {
        var a = await _m.UserAsync("bk1_a"); await _m.UserAsync("bk1_b");
        var first = await _m.WithBlocks(s => s.BlockAsync(a, "bk1_b"));
        Assert.Equal((BlockOutcome.Ok, true, true), (first.Outcome, first.IsBlocked, first.Changed));
        var again = await _m.WithBlocks(s => s.BlockAsync(a, "bk1_b"));
        Assert.Equal((BlockOutcome.Ok, true, false), (again.Outcome, again.IsBlocked, again.Changed));
        using (var db = _m.Db()) Assert.Equal(1, await db.MemberBlocks.CountAsync(b => b.BlockerId == a));

        var off = await _m.WithBlocks(s => s.UnblockAsync(a, "bk1_b"));
        Assert.Equal((BlockOutcome.Ok, false, true), (off.Outcome, off.IsBlocked, off.Changed));
        var offAgain = await _m.WithBlocks(s => s.UnblockAsync(a, "bk1_b"));
        Assert.Equal((BlockOutcome.Ok, false, false), (offAgain.Outcome, offAgain.IsBlocked, offAgain.Changed));
    }

    [Fact]
    public async Task A_member_cannot_block_themselves()
    {
        var a = await _m.UserAsync("bk2_a");
        Assert.Equal(BlockOutcome.SelfBlock, (await _m.WithBlocks(s => s.BlockAsync(a, "bk2_a"))).Outcome);
        using var db = _m.Db();
        Assert.Equal(0, await db.MemberBlocks.CountAsync(b => b.BlockerId == a));
    }

    [Fact]
    public async Task Unknown_private_and_sample_targets_all_answer_the_same_not_found()
    {
        var a = await _m.UserAsync("bk3_a");
        await _m.UserAsync("bk3_private", isPublic: false);
        await _m.UserAsync("bk3_sample", isPublic: true, isSample: true);
        foreach (var name in new[] { "bk3_nobody", "bk3_private", "bk3_sample", "", "   " })
        {
            var r = await _m.WithBlocks(s => s.BlockAsync(a, name));
            Assert.Equal((BlockOutcome.NotFound, false, false), (r.Outcome, r.IsBlocked, r.Changed));
        }
        using var db = _m.Db();
        Assert.Equal(0, await db.MemberBlocks.CountAsync(b => b.BlockerId == a));
    }

    [Fact]
    public async Task The_block_list_shows_only_the_members_own_blocks_never_who_blocked_them()
    {
        var a = await _m.UserAsync("bk4_a"); var b = await _m.UserAsync("bk4_b"); await _m.UserAsync("bk4_c");
        await _m.WithBlocks(s => s.BlockAsync(a, "bk4_c"));
        await _m.WithBlocks(s => s.BlockAsync(b, "bk4_a"));                                       // b blocked a: a must not learn that
        var mine = await _m.WithBlocks(s => s.ListAsync(a));
        Assert.Equal(new[] { "bk4_c" }, mine.Select(x => x.UserName));
    }

    [Fact]
    public async Task A_block_stops_sending_in_both_directions_and_starting_a_new_conversation_but_keeps_the_history()
    {
        var (a, b, conv, _) = await TalkingAsync("bk5");
        await _m.WithBlocks(s => s.BlockAsync(b, "bk5_a"));                                       // b blocks a

        Assert.Equal(MessagingOutcome.Unavailable, (await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("still there?")))).Outcome);
        Assert.Equal(MessagingOutcome.Unavailable, (await _m.WithMessaging(s => s.SendMessageAsync(b, conv, Msg.Send("go away")))).Outcome);   // the blocker cannot send either
        var history = await _m.WithMessaging(s => s.GetMessagesAsync(a, conv, null, 30));
        Assert.Contains(history!.Items, x => x.Body == "first message from a");                  // nothing was deleted

        var c = await _m.UserAsync("bk5_c");
        await _m.WithBlocks(s => s.BlockAsync(c, "bk5_d_missing"));                                // (no such member: no effect)
        var d = await _m.UserAsync("bk5_d");
        await _m.WithBlocks(s => s.BlockAsync(d, "bk5_c"));
        Assert.Equal(MessagingOutcome.NotFound, (await _m.WithMessaging(s => s.StartConversationAsync(c, Msg.Start("bk5_d")))).Outcome);
    }

    [Fact]
    public async Task Unblocking_makes_sending_possible_again()
    {
        var (a, b, conv, _) = await TalkingAsync("bk6");
        await _m.WithBlocks(s => s.BlockAsync(b, "bk6_a"));
        Assert.Equal(MessagingOutcome.Unavailable, (await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("x")))).Outcome);
        await _m.WithBlocks(s => s.UnblockAsync(b, "bk6_a"));
        Assert.Equal(MessagingOutcome.Created, (await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("back again")))).Outcome);
    }

    // ------------------------------------------------------------------ reporting
    [Fact]
    public async Task A_report_stores_a_snapshot_that_survives_the_sender_unsending()
    {
        var (a, b, conv, msg) = await TalkingAsync("rp1");
        var created = await _m.WithReports(s => s.ReportAsync(b, conv, msg, new ReportMessageRequest("Harassment", "please look")));
        Assert.Equal(ReportOutcome.Created, created.Outcome);

        await _m.WithMessaging(s => s.DeleteMessageAsync(a, conv, msg));                           // the sender unsends afterwards
        var page = await _m.WithReports(s => s.ListAsync("open", 1, 50));
        var row = Assert.Single(page.Items, r => r.ReporterUserName == "rp1_b");
        Assert.Equal("first message from a", row.SnapshotBody);                                    // the evidence is what was reported
        Assert.Equal("rp1_a", row.ReportedUserName);
        Assert.Equal("Harassment", row.Reason);
        Assert.Equal("open", row.Status);
    }

    [Fact]
    public async Task Only_the_recipient_of_a_message_that_has_not_been_unsent_can_report_it()
    {
        var (a, b, conv, msg) = await TalkingAsync("rp2");
        var outsider = await _m.UserAsync("rp2_x");
        var req = new ReportMessageRequest("Spam", null);
        Assert.Equal(ReportOutcome.NotFound, (await _m.WithReports(s => s.ReportAsync(a, conv, msg, req))).Outcome);          // the sender
        Assert.Equal(ReportOutcome.NotFound, (await _m.WithReports(s => s.ReportAsync(outsider, conv, msg, req))).Outcome);   // not a participant
        Assert.Equal(ReportOutcome.NotFound, (await _m.WithReports(s => s.ReportAsync(b, conv, 999999, req))).Outcome);       // no such message
        var other = await TalkingAsync("rp2o");
        Assert.Equal(ReportOutcome.NotFound, (await _m.WithReports(s => s.ReportAsync(b, other.Conv, msg, req))).Outcome);    // message from another conversation

        await _m.WithMessaging(s => s.DeleteMessageAsync(a, conv, msg));
        Assert.Equal(ReportOutcome.NotFound, (await _m.WithReports(s => s.ReportAsync(b, conv, msg, req))).Outcome);          // already unsent
        using var db = _m.Db();
        Assert.Equal(0, await db.MessageReports.CountAsync(r => r.SnapshotSenderUserName == "rp2_a"));
    }

    [Fact]
    public async Task Reporting_twice_stores_one_report()
    {
        var (_, b, conv, msg) = await TalkingAsync("rp3");
        var req = new ReportMessageRequest("Spam", null);
        Assert.Equal(ReportOutcome.Created, (await _m.WithReports(s => s.ReportAsync(b, conv, msg, req))).Outcome);
        Assert.Equal(ReportOutcome.AlreadyReported, (await _m.WithReports(s => s.ReportAsync(b, conv, msg, req))).Outcome);
        using var db = _m.Db();
        Assert.Equal(1, await db.MessageReports.CountAsync(r => r.SnapshotSenderUserName == "rp3_a"));
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("Nonsense")] [InlineData("1")] [InlineData("99")]
    public async Task An_unknown_reason_is_rejected_and_stores_nothing(string? reason)
    {
        var (_, b, conv, msg) = await TalkingAsync("rp4" + (reason ?? "null").Length + (reason ?? "n"));
        var r = await _m.WithReports(s => s.ReportAsync(b, conv, msg, new ReportMessageRequest(reason, null)));
        Assert.Equal(ReportOutcome.Invalid, r.Outcome);
        Assert.Contains("reason", r.Errors!.Keys);
    }

    [Fact]
    public async Task A_note_over_500_characters_or_with_control_characters_is_rejected_and_500_is_accepted()
    {
        var (_, b, conv, msg) = await TalkingAsync("rp5");
        Assert.Equal(ReportOutcome.Invalid, (await _m.WithReports(s => s.ReportAsync(b, conv, msg, new ReportMessageRequest("Spam", new string('n', 501))))).Outcome);
        Assert.Equal(ReportOutcome.Invalid, (await _m.WithReports(s => s.ReportAsync(b, conv, msg, new ReportMessageRequest("Spam", "bad\0note")))).Outcome);
        Assert.Equal(ReportOutcome.Created, (await _m.WithReports(s => s.ReportAsync(b, conv, msg, new ReportMessageRequest("spam", new string('n', 500))))).Outcome);   // reason is case-insensitive
    }

    // ------------------------------------------------------------------ the administrator's review
    [Fact]
    public async Task Admin_review_shows_snapshots_only_filters_by_status_and_records_each_decision_once()
    {
        var (_, b, conv, msg) = await TalkingAsync("ad1");
        await _m.WithReports(s => s.ReportAsync(b, conv, msg, new ReportMessageRequest("Threat", null)));
        var id = (await _m.WithReports(s => s.ListAsync("open", 1, 50))).Items.Single(r => r.ReporterUserName == "ad1_b").Id;

        Assert.Equal(ResolveOutcome.Invalid, (await _m.WithReports(s => s.ResolveAsync("an_admin", id, new ResolveReportRequest("banned", null)))).Outcome);
        Assert.Equal(ResolveOutcome.NotFound, (await _m.WithReports(s => s.ResolveAsync("an_admin", 999999, new ResolveReportRequest("dismissed", null)))).Outcome);
        var ok = await _m.WithReports(s => s.ResolveAsync("an_admin", id, new ResolveReportRequest("Dismissed", "not a problem")));
        Assert.Equal(ResolveOutcome.Ok, ok.Outcome);
        Assert.Equal(("dismissed", "an_admin", "not a problem"), (ok.Report!.Status, ok.Report.ReviewedBy, ok.Report.ResolutionNote));
        Assert.Equal(ResolveOutcome.AlreadyResolved, (await _m.WithReports(s => s.ResolveAsync("an_admin", id, new ResolveReportRequest("actioned", null)))).Outcome);   // decided once

        Assert.DoesNotContain((await _m.WithReports(s => s.ListAsync("open", 1, 50))).Items, r => r.Id == id);
        Assert.Contains((await _m.WithReports(s => s.ListAsync("dismissed", 1, 50))).Items, r => r.Id == id);
        Assert.Contains((await _m.WithReports(s => s.ListAsync("all", 1, 50))).Items, r => r.Id == id);
        Assert.DoesNotContain((await _m.WithReports(s => s.ListAsync("actioned", 1, 50))).Items, r => r.Id == id);
    }

    [Fact]
    public void The_admin_view_has_no_way_to_reach_the_conversation_or_neighbouring_messages()
    {
        var names = typeof(AdminMessageReportDto).GetProperties().Select(p => p.Name).ToList();
        Assert.DoesNotContain(names, n => n.Contains("Conversation", StringComparison.OrdinalIgnoreCase) || n is "MessageId" or "Messages");
    }

    // ------------------------------------------------------------------ privacy of conversations
    [Fact]
    public async Task Only_participants_reach_a_conversation_through_the_detail_and_message_services()
    {
        var (a, b, conv, _) = await TalkingAsync("pv1");
        var outsider = await _m.UserAsync("pv1_x");
        Assert.NotNull(await _m.WithDetails(s => s.GetDetailAsync(a, conv)));
        Assert.NotNull(await _m.WithDetails(s => s.GetDetailAsync(b, conv)));
        Assert.Null(await _m.WithDetails(s => s.GetDetailAsync(outsider, conv)));
        Assert.Null(await _m.WithMessaging(s => s.GetMessagesAsync(outsider, conv, null, 30)));
        Assert.Equal(MessagingOutcome.NotFound, (await _m.WithMessaging(s => s.SendMessageAsync(outsider, conv, Msg.Send("let me in")))).Outcome);
        Assert.Equal(MessagingOutcome.NotFound, await _m.WithMessaging(s => s.MarkReadAsync(outsider, conv, int.MaxValue)));
        Assert.Equal(0, await _m.WithMessaging(s => s.GetUnreadCountAsync(outsider)));
    }
}
