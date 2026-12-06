namespace MovieTV.Web.Services.AI.Routing;

public enum TrainingUse { Unknown, No, Yes }
public enum RetentionKind { Unknown, None, AbuseOnly, Retained }
public enum HumanAccess { Unknown, None, AbuseReviewOnly }

/// <summary>
/// What a provider's own terms say about prompts, recorded WITH its evidence. Every field defaults to "unknown", and unknown always
/// means not eligible for member-derived requests (fail closed). An administrator can disable a provider but can never grant privacy
/// eligibility from the dashboard: that changes only in reviewed code.
/// </summary>
public sealed record ProviderPrivacyPolicy(
    TrainingUse Training = TrainingUse.Unknown,
    RetentionKind Retention = RetentionKind.Unknown,
    int? RetentionDays = null,
    bool PurposeDocumented = false,
    bool RetainedDataDocumented = false,
    bool DeletionDocumented = false,
    HumanAccess HumanAccess = HumanAccess.Unknown,
    string? EvidenceUrl = null,
    DateOnly? VerifiedOn = null,
    bool IsLocal = false)
{
    public static ProviderPrivacyPolicy Unknown { get; } = new();
}

public enum EligibilityReason
{
    Eligible,
    Blocked,
    NoPool,
    NotApproved,
    TrainingNotVerifiedNo,
    RetentionNotVerified,
    RetentionTooLong,
    ScopeUndocumented,
    HumanAccessUnknown,
    EvidenceMissing,
    VerificationExpired,
}

public sealed record EligibilityDecision(bool Eligible, EligibilityReason Reason, string Message)
{
    internal static EligibilityDecision Yes(string message) => new(true, EligibilityReason.Eligible, message);
    internal static EligibilityDecision No(EligibilityReason reason, string message) => new(false, reason, message);
}

/// <summary>
/// The eligibility rule, evaluated separately for public-catalog and member-derived requests. Pure and deterministic, so it is
/// unit-testable and cannot be bypassed by configuration: approval flags live on the provider descriptor (code), not in settings.
/// </summary>
public static class ProviderEligibility
{
    /// <summary>Abuse-only retention is acceptable only up to this many days, and only when its scope is fully documented.</summary>
    public const int MaxAbuseRetentionDays = 30;

    public static EligibilityDecision Evaluate(ProviderDescriptor p, AiDataClass dataClass, DateOnly today, int maxEvidenceAgeDays)
    {
        ArgumentNullException.ThrowIfNull(p);
        if (p.BlockedReason is not null) return EligibilityDecision.No(EligibilityReason.Blocked, p.BlockedReason);
        if (p.Pool == AiPool.None) return EligibilityDecision.No(EligibilityReason.NoPool, $"{p.Class} providers are not in any provider pool.");

        if (dataClass == AiDataClass.PublicCatalog)
            return p.ApprovedPublic
                ? EligibilityDecision.Yes("Approved for public-catalog requests.")
                : EligibilityDecision.No(EligibilityReason.NotApproved, "Not approved for public-catalog requests.");

        if (dataClass == AiDataClass.MoodText)   // a fixed list in reviewed code, by the site owner's decision; it claims nothing about training
        {
            if (p.Id == AiRouter.FirstProvider && p.Pool == AiPool.Primary && p.ApprovedPublic)
                return EligibilityDecision.Yes("The site owner allows text typed into Mood Discovery to be sent here; the page says so.");
            if (p.Id == AiRouter.MemberDataProvider && p.Pool == AiPool.Local && p.ApprovedMemberDerived)
                return EligibilityDecision.Yes("Local inference: prompts stay on this machine.");
            return EligibilityDecision.No(EligibilityReason.NotApproved, "Mood Discovery text goes only to Groq or to Ollama on this machine.");
        }

        // ---- member-derived: the evidence must pass first, then an explicit approval is still required ----
        var v = p.Privacy;
        if (!v.IsLocal)
        {
            if (v.Training != TrainingUse.No)
                return EligibilityDecision.No(EligibilityReason.TrainingNotVerifiedNo, v.Training == TrainingUse.Yes
                    ? "The provider may use prompts for training or product improvement."
                    : "No-training commitment is not verified.");

            switch (v.Retention)
            {
                case RetentionKind.None:
                    break;
                case RetentionKind.AbuseOnly:
                    if (v.RetentionDays is null || v.RetentionDays > MaxAbuseRetentionDays)
                        return EligibilityDecision.No(EligibilityReason.RetentionTooLong, $"Abuse retention must be documented and at most {MaxAbuseRetentionDays} days.");
                    if (!(v.PurposeDocumented && v.RetainedDataDocumented && v.DeletionDocumented))
                        return EligibilityDecision.No(EligibilityReason.ScopeUndocumented, "Purpose, retained data and deletion policy must all be documented.");
                    if (v.HumanAccess == HumanAccess.Unknown)
                        return EligibilityDecision.No(EligibilityReason.HumanAccessUnknown, "Human access to retained prompts is not documented.");
                    break;
                default:
                    return EligibilityDecision.No(EligibilityReason.RetentionNotVerified, "Retention is unknown or not limited to abuse monitoring.");
            }

            if (string.IsNullOrWhiteSpace(v.EvidenceUrl))
                return EligibilityDecision.No(EligibilityReason.EvidenceMissing, "No evidence link is recorded for the privacy terms.");
            if (v.VerifiedOn is not { } verified || today.DayNumber - verified.DayNumber > maxEvidenceAgeDays)
                return EligibilityDecision.No(EligibilityReason.VerificationExpired, $"Privacy terms were not verified within the last {maxEvidenceAgeDays} days.");
        }

        return p.ApprovedMemberDerived
            ? EligibilityDecision.Yes(v.IsLocal ? "Local inference: prompts stay on this machine." : "Privacy evidence verified and explicitly approved.")
            : EligibilityDecision.No(EligibilityReason.NotApproved, "Evidence passes, but the provider has not been approved for member-derived requests.");
    }
}
