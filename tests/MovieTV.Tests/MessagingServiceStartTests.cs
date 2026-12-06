using Microsoft.EntityFrameworkCore;
using MovieTV.Tests.Infrastructure;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Messaging;
using MovieTV.Web.Services.Messaging;

namespace MovieTV.Tests;

/// <summary>Starting a conversation and who may reach it (service level: real services, real database, no HTTP).</summary>
public class MessagingServiceStartTests : IClassFixture<AppFactory>
{
    private readonly Msg _m;
    public MessagingServiceStartTests(AppFactory f) => _m = new Msg(f);

    [Fact]
    public async Task Two_public_members_can_start_a_conversation_and_the_first_message_is_sent()
    {
        var a = await _m.UserAsync("st_alice"); var b = await _m.UserAsync("st_bob");
        var r = await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("st_bob", "  Hi Bob!  ", "tok-start-1")));

        Assert.Equal(MessagingOutcome.Created, r.Outcome);
        Assert.Equal("Hi Bob!", r.Message!.Body);                 // trimmed
        Assert.True(r.Message.FromMe);
        Assert.Equal("st_bob", r.Conversation!.Other.UserName);
        Assert.Equal(r.Conversation.Id, r.Message.ConversationId);
        Assert.Equal("You: Hi Bob!", r.Conversation.LastPreview);

        using var db = _m.Db();
        var conv = await db.Conversations.SingleAsync(c => c.Id == r.Conversation.Id);
        Assert.Equal(a, conv.StartedById);                         // the starter is recorded for the daily limit
        Assert.True(string.CompareOrdinal(conv.UserLowId, conv.UserHighId) < 0);
        Assert.Equal(new[] { a, b }.OrderBy(x => x, StringComparer.Ordinal), new[] { conv.UserLowId, conv.UserHighId });
        Assert.Equal(r.Message.Id, conv.LastMessageId);
        var msg = await db.Messages.SingleAsync(x => x.ConversationId == conv.Id);
        Assert.Equal(a, msg.SenderId);
    }

    [Fact]
    public async Task The_recipient_sees_the_conversation_with_one_unread_message()
    {
        var a = await _m.UserAsync("st_u_alice"); var b = await _m.UserAsync("st_u_bob");
        await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("st_u_bob", "Ping")));

        var inbox = await _m.WithMessaging(s => s.ListConversationsAsync(b, 1, 20));
        var item = Assert.Single(inbox.Items);
        Assert.Equal("st_u_alice", item.Other.UserName);
        Assert.Equal(1, item.UnreadCount);
        Assert.Equal("Ping", item.LastPreview);
        Assert.Equal(1, await _m.WithMessaging(s => s.GetUnreadCountAsync(b)));
        Assert.Equal(0, await _m.WithMessaging(s => s.GetUnreadCountAsync(a)));   // my own message is never unread for me
    }

    // ------------------------------------------------------------------ eligibility matrix
    [Theory]
    [InlineData(true, true, false, MessagingOutcome.Created)]     // public -> public
    [InlineData(false, true, false, MessagingOutcome.NotEligible)] // my profile is private
    [InlineData(true, false, false, MessagingOutcome.NotFound)]   // target private: same answer as unknown
    [InlineData(true, true, true, MessagingOutcome.NotFound)]     // target is a sample member
    public async Task Eligibility_matrix_for_a_new_conversation(bool initiatorPublic, bool targetPublic, bool targetSample, MessagingOutcome expected)
    {
        var tag = $"{(initiatorPublic ? 1 : 0)}{(targetPublic ? 1 : 0)}{(targetSample ? 1 : 0)}";
        var a = await _m.UserAsync("mx_init" + tag, initiatorPublic);
        await _m.UserAsync("mx_target" + tag, targetPublic, targetSample);

        var r = await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("mx_target" + tag)));
        Assert.Equal(expected, r.Outcome);

        using var db = _m.Db();
        Assert.Equal(expected == MessagingOutcome.Created ? 1 : 0, await db.Conversations.CountAsync(c => c.StartedById == a));
    }

    [Fact]
    public async Task A_sample_member_cannot_start_a_conversation_even_with_a_public_profile()
    {
        var sample = await _m.UserAsync("el_sample_init", isPublic: true, isSample: true);
        await _m.UserAsync("el_real_target");
        Assert.Equal(MessagingOutcome.NotEligible, (await _m.WithMessaging(s => s.StartConversationAsync(sample, Msg.Start("el_real_target")))).Outcome);
    }

    [Fact]
    public async Task Unknown_private_and_sample_targets_all_answer_the_same_not_found_with_no_detail()
    {
        var a = await _m.UserAsync("nf_alice");
        await _m.UserAsync("nf_private", false); await _m.UserAsync("nf_sample", true, true);
        var results = new[]
        {
            await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("nf_missing"))),
            await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("nf_private"))),
            await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("nf_sample"))),
            await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("no such user!"))),
        };
        Assert.All(results, r => { Assert.Equal(MessagingOutcome.NotFound, r.Outcome); Assert.Null(r.Message); Assert.Null(r.Conversation); Assert.Null(r.Errors); });
    }

    [Fact]
    public async Task User_names_are_matched_case_insensitively()
    {
        var a = await _m.UserAsync("ci_alice"); await _m.UserAsync("ci_Bob");
        Assert.Equal(MessagingOutcome.Created, (await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("  CI_BOB  ")))).Outcome);
    }

    [Fact]
    public async Task Messaging_yourself_is_rejected()
    {
        var a = await _m.UserAsync("self_alice");
        Assert.Equal(MessagingOutcome.SelfTarget, (await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("self_alice")))).Outcome);
        Assert.Equal(MessagingOutcome.SelfTarget, (await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("SELF_ALICE")))).Outcome);
        using var db = _m.Db();
        Assert.Equal(0, await db.Conversations.CountAsync(c => c.StartedById == a));
    }

    // ------------------------------------------------------------------ order of the checks
    [Fact]
    public async Task Checks_run_in_the_documented_order()
    {
        var priv = await _m.UserAsync("ord_private", false);
        var pub = await _m.UserAsync("ord_public");
        await _m.UserAsync("ord_target_private", false);

        // own profile private wins over self-target, invalid body and unknown target
        Assert.Equal(MessagingOutcome.NotEligible, (await _m.WithMessaging(s => s.StartConversationAsync(priv, Msg.Start("ord_private", "")))).Outcome);
        Assert.Equal(MessagingOutcome.NotEligible, (await _m.WithMessaging(s => s.StartConversationAsync(priv, Msg.Start("ord_nobody", "")))).Outcome);
        // self wins over an invalid body
        Assert.Equal(MessagingOutcome.SelfTarget, (await _m.WithMessaging(s => s.StartConversationAsync(pub, Msg.Start("ord_public", "")))).Outcome);
        // invalid body wins over an unknown or private target (so the body error does not hint at the target)
        Assert.Equal(MessagingOutcome.Invalid, (await _m.WithMessaging(s => s.StartConversationAsync(pub, Msg.Start("ord_nobody", "  ")))).Outcome);
        Assert.Equal(MessagingOutcome.Invalid, (await _m.WithMessaging(s => s.StartConversationAsync(pub, Msg.Start("ord_target_private", "")))).Outcome);
        // not found wins over a throttled sender
        var conv = await _m.ConversationAsync(pub, await _m.UserAsync("ord_buddy"));
        await _m.SeedManyAsync(conv, pub, MessagingLimits.MessagesPerMinute, DateTime.UtcNow);
        Assert.Equal(MessagingOutcome.NotFound, (await _m.WithMessaging(s => s.StartConversationAsync(pub, Msg.Start("ord_target_private")))).Outcome);
        // and a throttled sender is rejected once everything else is fine
        await _m.UserAsync("ord_ok_target");
        Assert.Equal(MessagingOutcome.Throttled, (await _m.WithMessaging(s => s.StartConversationAsync(pub, Msg.Start("ord_ok_target")))).Outcome);
    }

    [Fact]
    public async Task A_missing_user_name_is_a_validation_error()
    {
        var a = await _m.UserAsync("mu_alice");
        var r = await _m.WithMessaging(s => s.StartConversationAsync(a, new StartConversationRequest(null, "Hello", null)));
        Assert.Equal(MessagingOutcome.Invalid, r.Outcome);
        Assert.True(r.Errors!.ContainsKey("userName"));
    }

    // ------------------------------------------------------------------ one conversation per pair
    [Fact]
    public async Task Starting_again_sends_into_the_existing_conversation_from_either_side()
    {
        var a = await _m.UserAsync("ex_alice"); var b = await _m.UserAsync("ex_bob");
        var first = await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("ex_bob", "one")));
        var second = await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("ex_bob", "two")));
        var reverse = await _m.WithMessaging(s => s.StartConversationAsync(b, Msg.Start("ex_alice", "three")));

        Assert.Equal(MessagingOutcome.Created, second.Outcome);
        Assert.Equal(first.Conversation!.Id, second.Conversation!.Id);
        Assert.Equal(first.Conversation.Id, reverse.Conversation!.Id);
        using var db = _m.Db();
        Assert.Equal(1, await db.Conversations.CountAsync(c => c.UserLowId == a || c.UserHighId == a));
        Assert.Equal(3, await db.Messages.CountAsync(m => m.ConversationId == first.Conversation.Id));
    }

    [Fact]
    public async Task An_existing_conversation_needs_no_eligibility_even_when_both_profiles_are_private()
    {
        var a = await _m.UserAsync("pv_alice"); var b = await _m.UserAsync("pv_bob");
        var first = await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("pv_bob")));
        await _m.SetPublicAsync("pv_alice", false); await _m.SetPublicAsync("pv_bob", false);

        var again = await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("pv_bob", "still here")));
        Assert.Equal(MessagingOutcome.Created, again.Outcome);
        Assert.Equal(first.Conversation!.Id, again.Conversation!.Id);
        // a brand new pair is still refused for a private member
        await _m.UserAsync("pv_carol");
        Assert.Equal(MessagingOutcome.NotEligible, (await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("pv_carol")))).Outcome);
    }

    [Fact]
    public async Task Existing_conversation_stays_readable_and_usable_after_either_member_goes_private()
    {
        var a = await _m.UserAsync("hist_alice"); var b = await _m.UserAsync("hist_bob");
        var conv = (await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("hist_bob", "before")))).Conversation!.Id;
        await _m.SetPublicAsync("hist_bob", false);      // the OTHER member goes private
        await _m.SetPublicAsync("hist_alice", false);    // and so do I

        Assert.Equal(1, (await _m.WithMessaging(s => s.GetMessagesAsync(a, conv, null, 30)))!.Items.Count);
        Assert.Equal(1, (await _m.WithMessaging(s => s.GetMessagesAsync(b, conv, null, 30)))!.Items.Count);
        Assert.Equal(MessagingOutcome.Created, (await _m.WithMessaging(s => s.SendMessageAsync(a, conv, Msg.Send("after")))).Outcome);
        Assert.Equal(MessagingOutcome.Created, (await _m.WithMessaging(s => s.SendMessageAsync(b, conv, Msg.Send("reply")))).Outcome);
        Assert.Equal(3, (await _m.WithMessaging(s => s.GetMessagesAsync(a, conv, null, 30)))!.Items.Count);
    }

    [Fact]
    public async Task Profile_available_is_computed_at_read_time_from_the_visibility_rule()
    {
        var a = await _m.UserAsync("pa_alice"); await _m.UserAsync("pa_bob");
        var conv = (await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("pa_bob")))).Conversation!.Id;

        Assert.True((await _m.WithMessaging(s => s.ListConversationsAsync(a, 1, 20))).Items.Single().Other.ProfileAvailable);
        Assert.True((await _m.WithDetails(d => d.GetDetailAsync(a, conv)))!.Other.ProfileAvailable);

        await _m.SetPublicAsync("pa_bob", false);
        Assert.False((await _m.WithMessaging(s => s.ListConversationsAsync(a, 1, 20))).Items.Single().Other.ProfileAvailable);
        Assert.False((await _m.WithDetails(d => d.GetDetailAsync(a, conv)))!.Other.ProfileAvailable);

        await _m.SetPublicAsync("pa_bob", true);
        Assert.True((await _m.WithMessaging(s => s.ListConversationsAsync(a, 1, 20))).Items.Single().Other.ProfileAvailable);
    }

    // ------------------------------------------------------------------ only the two participants
    [Fact]
    public async Task Only_the_two_participants_can_reach_a_conversation()
    {
        var a = await _m.UserAsync("pt_alice"); var b = await _m.UserAsync("pt_bob"); var x = await _m.UserAsync("pt_eve");
        var start = await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("pt_bob", "secret")));
        var conv = start.Conversation!.Id; var msgId = start.Message!.Id;

        Assert.Null(await _m.WithMessaging(s => s.GetMessagesAsync(x, conv, null, 30)));
        Assert.Null(await _m.WithDetails(d => d.GetDetailAsync(x, conv)));
        Assert.Equal(MessagingOutcome.NotFound, (await _m.WithMessaging(s => s.SendMessageAsync(x, conv, Msg.Send("hi")))).Outcome);
        Assert.Equal(MessagingOutcome.NotFound, await _m.WithMessaging(s => s.MarkReadAsync(x, conv, msgId)));
        Assert.Equal(MessagingOutcome.NotFound, await _m.WithMessaging(s => s.DeleteMessageAsync(x, conv, msgId)));
        Assert.Empty((await _m.WithMessaging(s => s.ListConversationsAsync(x, 1, 20))).Items);
        Assert.Equal(0, await _m.WithMessaging(s => s.GetUnreadCountAsync(x)));
        // nothing changed
        using var db = _m.Db();
        Assert.Equal(1, await db.Messages.CountAsync(m => m.ConversationId == conv));
        Assert.Null((await db.Messages.SingleAsync(m => m.Id == msgId)).DeletedUtc);
    }

    [Fact]
    public async Task Unknown_conversation_ids_answer_like_other_peoples_conversations()
    {
        var a = await _m.UserAsync("uk_alice"); var b = await _m.UserAsync("uk_bob"); var x = await _m.UserAsync("uk_eve");
        var conv = (await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("uk_bob")))).Conversation!.Id;
        Assert.Equal(await Probe(x, conv), await Probe(x, 987654));
    }

    private async Task<string> Probe(string user, int conv) =>
        string.Join("|",
            (await _m.WithMessaging(s => s.GetMessagesAsync(user, conv, null, 30))) is null,
            (await _m.WithDetails(d => d.GetDetailAsync(user, conv))) is null,
            (await _m.WithMessaging(s => s.SendMessageAsync(user, conv, Msg.Send("x")))).Outcome,
            await _m.WithMessaging(s => s.MarkReadAsync(user, conv, 1)),
            await _m.WithMessaging(s => s.DeleteMessageAsync(user, conv, 1)));

    [Fact]
    public async Task New_message_screen_resolution_follows_the_same_rules()
    {
        var a = await _m.UserAsync("rs_alice"); await _m.UserAsync("rs_bob"); await _m.UserAsync("rs_priv", false);
        var priv = await _m.UserAsync("rs_private_me", false);

        var ready = await _m.WithDetails(d => d.ResolveNewAsync(a, "rs_bob"));
        Assert.Equal(NewConversationStatus.Ready, ready.Status);
        Assert.Equal("Display rs_bob", ready.DisplayName);
        Assert.Equal(NewConversationStatus.NotFound, (await _m.WithDetails(d => d.ResolveNewAsync(a, "rs_priv"))).Status);
        Assert.Equal(NewConversationStatus.NotFound, (await _m.WithDetails(d => d.ResolveNewAsync(a, "nobody_here"))).Status);
        Assert.Equal(NewConversationStatus.SelfTarget, (await _m.WithDetails(d => d.ResolveNewAsync(a, "rs_alice"))).Status);
        Assert.Equal(NewConversationStatus.NotEligible, (await _m.WithDetails(d => d.ResolveNewAsync(priv, "rs_bob"))).Status);

        var conv = (await _m.WithMessaging(s => s.StartConversationAsync(a, Msg.Start("rs_bob")))).Conversation!.Id;
        var existing = await _m.WithDetails(d => d.ResolveNewAsync(a, "rs_bob"));
        Assert.Equal(NewConversationStatus.Existing, existing.Status);
        Assert.Equal(conv, existing.ConversationId);
    }
}
