using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

/// <summary>The fail-closed privacy gate, the provider catalog's invariants and the data-minimisation helpers.</summary>
public class AiProviderPrivacyTests
{
    private static readonly DateOnly Today = new(2026, 11, 28);

    private static ProviderDescriptor Cloud(ProviderPrivacyPolicy privacy, bool approvedMember = true, bool approvedPublic = true, string? blocked = null, AiPool pool = AiPool.Primary) =>
        new("test", "Test", ProviderClass.PrimaryFree, pool, "free", approvedPublic, approvedMember, privacy, "https://docs.example", Today, blocked);

    private static ProviderPrivacyPolicy Good() => new(TrainingUse.No, RetentionKind.None, null, true, true, true, HumanAccess.None, "https://e.example", Today);

    private static EligibilityDecision Member(ProviderDescriptor d, int maxAge = 90) => ProviderEligibility.Evaluate(d, AiDataClass.MemberDerived, Today, maxAge);

    // ---- the member-derived rule ------------------------------------------------------------------------------------
    [Fact]
    public void Zero_retention_with_a_verified_no_training_commitment_and_an_approval_is_eligible()
    {
        Assert.True(Member(Cloud(Good())).Eligible);
    }

    [Theory]
    [InlineData(TrainingUse.Unknown)]
    [InlineData(TrainingUse.Yes)]
    public void Training_that_is_unknown_or_allowed_is_never_eligible(TrainingUse training)
    {
        var d = Member(Cloud(Good() with { Training = training }));
        Assert.False(d.Eligible); Assert.Equal(EligibilityReason.TrainingNotVerifiedNo, d.Reason);
    }

    [Theory]
    [InlineData(RetentionKind.Unknown)]
    [InlineData(RetentionKind.Retained)]
    public void Retention_that_is_unknown_or_general_is_never_eligible(RetentionKind retention)
    {
        Assert.Equal(EligibilityReason.RetentionNotVerified, Member(Cloud(Good() with { Retention = retention })).Reason);
    }

    [Fact]
    public void Abuse_only_retention_needs_at_most_30_days_and_a_fully_documented_scope_and_human_access()
    {
        var abuse = Good() with { Retention = RetentionKind.AbuseOnly, RetentionDays = 30 };
        Assert.True(Member(Cloud(abuse)).Eligible);
        Assert.Equal(EligibilityReason.RetentionTooLong, Member(Cloud(abuse with { RetentionDays = 31 })).Reason);
        Assert.Equal(EligibilityReason.RetentionTooLong, Member(Cloud(abuse with { RetentionDays = null })).Reason);
        Assert.Equal(EligibilityReason.ScopeUndocumented, Member(Cloud(abuse with { PurposeDocumented = false })).Reason);
        Assert.Equal(EligibilityReason.ScopeUndocumented, Member(Cloud(abuse with { RetainedDataDocumented = false })).Reason);
        Assert.Equal(EligibilityReason.ScopeUndocumented, Member(Cloud(abuse with { DeletionDocumented = false })).Reason);
        Assert.Equal(EligibilityReason.HumanAccessUnknown, Member(Cloud(abuse with { HumanAccess = HumanAccess.Unknown })).Reason);
    }

    [Fact]
    public void Evidence_is_required_and_expires_after_the_configured_number_of_days()
    {
        Assert.Equal(EligibilityReason.EvidenceMissing, Member(Cloud(Good() with { EvidenceUrl = null })).Reason);
        Assert.Equal(EligibilityReason.VerificationExpired, Member(Cloud(Good() with { VerifiedOn = null })).Reason);
        Assert.True(Member(Cloud(Good() with { VerifiedOn = Today.AddDays(-90) })).Eligible);                 // exactly 90 days old still counts
        Assert.Equal(EligibilityReason.VerificationExpired, Member(Cloud(Good() with { VerifiedOn = Today.AddDays(-91) })).Reason);
        Assert.True(Member(Cloud(Good() with { VerifiedOn = Today.AddDays(-91) }), maxAge: 120).Eligible);    // the limit is configurable
    }

    [Fact]
    public void Passing_evidence_is_not_enough_an_explicit_approval_is_still_required()
    {
        var d = Member(Cloud(Good(), approvedMember: false));
        Assert.False(d.Eligible); Assert.Equal(EligibilityReason.NotApproved, d.Reason);
    }

    [Fact]
    public void A_blocked_provider_or_one_outside_every_pool_is_never_eligible_for_anything()
    {
        foreach (var cls in new[] { AiDataClass.PublicCatalog, AiDataClass.MemberDerived })
        {
            Assert.Equal(EligibilityReason.Blocked, ProviderEligibility.Evaluate(Cloud(Good(), blocked: "waiting for a reply"), cls, Today, 90).Reason);
            Assert.Equal(EligibilityReason.NoPool, ProviderEligibility.Evaluate(Cloud(Good(), pool: AiPool.None), cls, Today, 90).Reason);
        }
    }

    [Fact]
    public void Public_eligibility_needs_only_the_public_approval_and_is_decided_separately()
    {
        var d = Cloud(ProviderPrivacyPolicy.Unknown, approvedMember: false, approvedPublic: true);
        Assert.True(ProviderEligibility.Evaluate(d, AiDataClass.PublicCatalog, Today, 90).Eligible);
        Assert.False(Member(d).Eligible);
        Assert.False(ProviderEligibility.Evaluate(Cloud(Good(), approvedPublic: false), AiDataClass.PublicCatalog, Today, 90).Eligible);
    }

    // ---- the real catalog -------------------------------------------------------------------------------------------
    [Fact]
    public void Every_catalog_entry_is_structurally_valid_and_ids_are_unique()
    {
        Assert.All(ProviderCatalog.All, d => Assert.Null(ProviderCatalog.Validate(d)));
        Assert.Equal(ProviderCatalog.All.Count, ProviderCatalog.All.Select(d => d.Id).Distinct().Count());
        Assert.True(ProviderCatalog.All.Count >= 19);                                      // the whole Stage 0 inventory is listed
    }

    [Fact]
    public void Trial_paid_ineligible_and_blocked_providers_are_in_no_pool_and_approved_for_nothing()
    {
        foreach (var d in ProviderCatalog.All.Where(d => d.Class is ProviderClass.TrialOnly or ProviderClass.PaidOnly or ProviderClass.Ineligible || d.BlockedReason is not null))
        {
            Assert.Equal(AiPool.None, d.Pool);
            Assert.False(d.ApprovedPublic); Assert.False(d.ApprovedMemberDerived);
            Assert.False(d.HasAdapter);                                                    // no adapter is claimed for a provider that cannot be used
        }
    }

    [Theory]
    [InlineData("nvidia")] [InlineData("sambanova")] [InlineData("cerebras")] [InlineData("zai")]
    public void Providers_awaiting_written_confirmation_are_blocked_and_never_eligible(string id)
    {
        var d = ProviderCatalog.All.Single(x => x.Id == id);
        Assert.NotNull(d.BlockedReason);
        foreach (var cls in new[] { AiDataClass.PublicCatalog, AiDataClass.MemberDerived })
            Assert.False(ProviderEligibility.Evaluate(d, cls, Today, 90).Eligible);
        var registry = new AiProviderRegistry();
        Assert.Throws<InvalidOperationException>(() => registry.Connect(new FakeLlm(id)));   // an adapter cannot even be connected
    }

    [Fact]
    public void Only_local_inference_is_approved_for_member_derived_requests_today()
    {
        var approved = ProviderCatalog.All.Where(d => d.ApprovedMemberDerived).Select(d => d.Id).ToList();
        Assert.Equal(new[] { "ollama-local" }, approved);
        Assert.All(new[] { "gemini-free", "groq", "cloudflare", "openrouter-free", "cohere" }, id =>
            Assert.False(Member(ProviderCatalog.All.Single(d => d.Id == id)).Eligible));
    }

    [Fact]
    public void Cloudflare_passes_the_evidence_check_but_stays_out_of_member_derived_use_until_it_is_approved()
    {
        var cf = ProviderCatalog.All.Single(d => d.Id == "cloudflare");
        var d = ProviderEligibility.Evaluate(cf, AiDataClass.MemberDerived, new DateOnly(2026, 12, 1), 90);
        Assert.Equal(EligibilityReason.NotApproved, d.Reason);                             // the evidence is fine; the approval is what is missing
        Assert.True(ProviderEligibility.Evaluate(cf, AiDataClass.PublicCatalog, new DateOnly(2026, 12, 1), 90).Eligible);
    }

    [Fact]
    public void Groq_and_Gemini_and_OpenRouter_are_public_only_for_stated_reasons()
    {
        Assert.Equal(EligibilityReason.TrainingNotVerifiedNo, Member(ProviderCatalog.All.Single(d => d.Id == "groq")).Reason);
        Assert.Equal(EligibilityReason.TrainingNotVerifiedNo, Member(ProviderCatalog.All.Single(d => d.Id == "gemini-free")).Reason);
        Assert.Equal(EligibilityReason.TrainingNotVerifiedNo, Member(ProviderCatalog.All.Single(d => d.Id == "openrouter-free")).Reason);
        Assert.Equal(TrainingUse.Yes, ProviderCatalog.All.Single(d => d.Id == "gemini-free").Privacy.Training);
        Assert.True(ProviderCatalog.All.Single(d => d.Id == "openrouter-free").Aggregator);
    }

    [Fact]
    public void The_registry_has_no_maximum_and_rejects_duplicates_invalid_ids_and_structurally_invalid_providers()
    {
        var registry = new AiProviderRegistry(Array.Empty<ProviderDescriptor>());
        for (var i = 0; i < 200; i++) registry.Add(Cloud(Good()) with { Id = "extra-" + i });
        Assert.Equal(200, registry.Descriptors.Count);
        Assert.Throws<ArgumentException>(() => registry.Add(Cloud(Good()) with { Id = "extra-1" }));
        Assert.Throws<ArgumentException>(() => registry.Add(Cloud(Good()) with { Id = "Bad Id" }));
        Assert.Throws<ArgumentException>(() => registry.Add(Cloud(Good(), blocked: "x") with { Id = "blocked-in-pool" }));
        Assert.Throws<ArgumentException>(() => registry.Add(Cloud(Good()) with { Id = "paid-in-pool", Class = ProviderClass.PaidOnly }));
        Assert.Throws<ArgumentException>(() => registry.Add(Cloud(ProviderPrivacyPolicy.Unknown) with { Id = "bad-member-approval" }));   // member approval without a no-training commitment
        Assert.Throws<ArgumentException>(() => registry.Connect(new FakeLlm("never-registered")));
    }

    // ---- classification and minimisation ----------------------------------------------------------------------------
    [Fact]
    public void Only_compare_without_user_text_is_public_everything_else_is_member_derived()
    {
        Assert.Equal(AiDataClass.PublicCatalog, AiRequestClassifier.Classify(AiCapability.Compare));
        Assert.Equal(AiDataClass.MemberDerived, AiRequestClassifier.Classify(AiCapability.Compare, hasUserText: true));
        foreach (var cap in new[] { AiCapability.MoodInterpret, AiCapability.MoodDiscover, AiCapability.Personalized, AiCapability.Chat })
        {
            Assert.Equal(AiDataClass.MemberDerived, AiRequestClassifier.Classify(cap));
            Assert.Equal(AiDataClass.MemberDerived, AiRequestClassifier.Classify(cap, hasUserText: false));   // the capability decides, not the caller's claim
        }
    }

    [Fact]
    public void The_prompt_scrubber_removes_emails_links_and_phone_numbers_and_controls_and_caps_length()
    {
        var s = PromptScrubber.Scrub("write to bob.smith@example.com, see https://x.example/a?b=1 or www.site.org, call +90 555 123 45 67 or (212) 555-0100\u0007");
        Assert.DoesNotContain("@", s); Assert.DoesNotContain("http", s); Assert.DoesNotContain("www", s);
        Assert.DoesNotContain("555", s); Assert.False(s.Contains('\u0007'));   // a char search is ordinal; a culture-sensitive string search ignores control characters
        Assert.Contains("[email]", s); Assert.Contains("[link]", s); Assert.Contains("[number]", s);
        Assert.Equal(40, PromptScrubber.Scrub(new string('a', 500), 40).Length);
        Assert.Equal("", PromptScrubber.Scrub(null)); Assert.Equal("a funny film from 1994", PromptScrubber.Scrub("a funny film from 1994"));   // a year is not a phone number
        Assert.DoesNotContain("\"", PromptScrubber.Scrub("say \"hi\""));
    }
}
