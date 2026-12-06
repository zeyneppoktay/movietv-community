using System.Text.RegularExpressions;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Services.Messaging;
using MovieTV.Web.Services.Social;

namespace MovieTV.Tests;

/// <summary>Phase B, Step B1: the pure rules that every messaging path must share (who may start a conversation, the canonical pair, the text rule).</summary>
public class MessagingRulesTests
{
    // ---------------------------------------------------------------- who may start a conversation

    [Theory]
    //        sample public expected
    [InlineData(false, true,  true)]     // a real member with a public profile
    [InlineData(false, false, false)]    // a private member may not start conversations
    [InlineData(true,  true,  false)]    // sample members never take part, however public
    [InlineData(true,  false, false)]
    public void CanInitiate_needs_a_real_member_with_a_public_profile(bool sample, bool isPublic, bool expected) =>
        Assert.Equal(expected, MessagingEligibility.CanInitiate(sample, isPublic, "me"));

    [Fact]
    public void CanInitiate_needs_a_member_id() => Assert.False(MessagingEligibility.CanInitiate(false, true, ""));

    [Theory]
    //        sample public self  expected
    [InlineData(false, true,  false, true)]    // a public real member
    [InlineData(false, false, false, false)]   // a private member is not a target (Visibility hides them)
    [InlineData(true,  true,  false, false)]   // sample members are visible demo data but can never be messaged
    [InlineData(true,  false, false, false)]
    [InlineData(false, true,  true,  false)]   // not yourself, even though your own profile is visible to you
    [InlineData(false, false, true,  false)]
    public void CanBeTarget_follows_the_rule(bool sample, bool isPublic, bool self, bool expected)
    {
        var initiator = "initiator";
        var target = self ? initiator : "someone-else";
        Assert.Equal(expected, MessagingEligibility.CanBeTarget(sample, isPublic, target, initiator));
    }

    [Fact]
    public void CanBeTarget_never_matches_an_anonymous_or_empty_initiator()
    {
        Assert.False(MessagingEligibility.CanBeTarget(false, true, "t", null));
        Assert.False(MessagingEligibility.CanBeTarget(false, true, "t", ""));
        Assert.False(MessagingEligibility.CanBeTarget(false, true, "", ""));
    }

    // ---------------------------------------------------------------- canonical pair and participant test

    [Fact]
    public void Canonical_puts_the_ordinally_smaller_id_first_whatever_the_argument_order()
    {
        Assert.Equal(("a", "b"), ConversationPair.Canonical("a", "b"));
        Assert.Equal(("a", "b"), ConversationPair.Canonical("b", "a"));
        Assert.Equal(("B", "a"), ConversationPair.Canonical("a", "B"));    // ordinal: upper case sorts before lower case, like SQLite's BINARY collation
    }

    [Theory]
    [InlineData("a", "a")]
    [InlineData("", "a")]
    [InlineData("a", "")]
    public void Canonical_rejects_a_conversation_with_nobody_or_with_yourself(string x, string y) =>
        Assert.Throws<ArgumentException>(() => ConversationPair.Canonical(x, y));

    [Fact]
    public void Participant_matches_exactly_the_two_members()
    {
        var c = new Conversation { Id = 1, UserLowId = "a", UserHighId = "b" };
        var other = new Conversation { Id = 2, UserLowId = "c", UserHighId = "d" };
        var all = new[] { c, other }.AsQueryable();

        Assert.Equal(new[] { 1 }, all.Where(ConversationPair.Participant("a")).Select(x => x.Id));
        Assert.Equal(new[] { 1 }, all.Where(ConversationPair.Participant("b")).Select(x => x.Id));
        Assert.Empty(all.Where(ConversationPair.Participant("admin-user-id")));       // an administrator is not a participant
        Assert.Empty(all.Where(ConversationPair.Participant("")));
    }

    [Fact]
    public void OtherId_and_IsLow_pick_the_right_side()
    {
        var c = new Conversation { UserLowId = "a", UserHighId = "b" };
        Assert.Equal("b", ConversationPair.OtherId(c, "a"));
        Assert.Equal("a", ConversationPair.OtherId(c, "b"));
        Assert.Null(ConversationPair.OtherId(c, "x"));
        Assert.True(ConversationPair.IsLow(c, "a"));
        Assert.False(ConversationPair.IsLow(c, "b"));
    }

    // ---------------------------------------------------------------- message text rule (reuses ProfileTextRules)

    [Fact]
    public void A_message_may_have_line_breaks_tabs_unicode_and_emoji()
    {
        Assert.Null(ProfileTextRules.CheckMessage("Hi!\nDid you see it? 🎬\r\n\tLoved the Türkçe dub — çok iyi."));
        Assert.Null(ProfileTextRules.CheckMessage("Sam 👩‍💻"));      // zero-width JOINER inside an emoji stays allowed
        Assert.Null(ProfileTextRules.CheckMessage(""));               // emptiness is the service's check, not this rule's
    }

    [Theory]
    [InlineData("evil‮text")]     // right-to-left override
    [InlineData("iso⁧late⁩")]
    [InlineData("zero​width")]
    [InlineData("﻿bom")]
    [InlineData("nul\u0000byte")]
    [InlineData("bell\u0007")]
    public void A_message_with_control_or_invisible_direction_characters_is_refused_with_a_message_specific_text(string body) =>
        Assert.Equal("A message " + ProfileTextRules.BadCharacters, ProfileTextRules.CheckMessage(body));

    // ---------------------------------------------------------------- guard: the profile flags are tested in ONE place for messaging

    [Fact]
    public void Messaging_code_never_tests_the_profile_flags_itself_only_MessagingEligibility_and_Visibility_do()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MovieTV.slnx"))) dir = dir.Parent;
        Assert.True(dir is not null, "Could not find the solution root (MovieTV.slnx) to scan the source.");

        var sep = Path.DirectorySeparatorChar;
        var flags = new Regex(@"IsProfilePublic|\bIsSample\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        var offenders = new List<string>();
        var scanned = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(dir!.FullName, "src", "MovieTV.Web"), "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(dir.FullName, file);
            if (rel.Contains($"{sep}obj{sep}") || rel.Contains($"{sep}bin{sep}") || rel.Contains($"{sep}Migrations{sep}")) continue;
            if (!rel.Contains("Messag", StringComparison.OrdinalIgnoreCase)) continue;                // messaging files only (services, controllers, models, views' code)
            var name = Path.GetFileName(file);
            if (name is "MessagingEligibility.cs" or "Messaging.cs") continue;                       // the rule itself; the entity file declares no flags
            scanned++;
            var n = 0;
            foreach (var line in File.ReadLines(file))
            {
                n++;
                if (line.TrimStart().StartsWith("//")) continue;     // comments may describe the rule
                if (flags.IsMatch(line)) offenders.Add($"{rel}:{n}");
            }
        }
        Assert.True(scanned >= 3, "The scan found almost no messaging files; the path filter is wrong.");
        Assert.True(offenders.Count == 0, "Messaging code tests IsProfilePublic / IsSample directly instead of using MessagingEligibility / Visibility: " + string.Join(", ", offenders));
    }
}
