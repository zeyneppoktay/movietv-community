namespace MovieTV.Web.Services.AI.Routing;

/// <summary>The five AI capabilities the application exposes (they mirror the methods of <see cref="IAIProvider"/>).</summary>
public enum AiCapability { MoodInterpret, MoodDiscover, Personalized, Compare, Chat }

/// <summary>
/// What a request may reveal. Decided on the server from the capability, never by the browser.
/// <list type="bullet">
/// <item><b>PublicCatalog</b>: only catalog facts (TMDB ids, titles, genres, aggregate ratings). No member data and no user-typed text.</item>
/// <item><b>MemberDerived</b>: a member's own signals (ratings, watch history, preferences) or any text a member typed.</item>
/// <item><b>MoodText</b>: the text a member typed into Mood Discovery plus public title details, nothing else about the member. By the site
/// owner's decision it goes to Groq first, then Ollama. Only the Mood Discovery pipeline can mark a request this way (see <see cref="AiFeatureScope"/>).</item>
/// </list>
/// </summary>
public enum AiDataClass { PublicCatalog = 0, MemberDerived = 1, MoodText = 2 }

public static class AiRequestClassifier
{
    /// <summary>
    /// Only Compare without a free-text question is public. Mood, personalized and chat requests all carry member data or
    /// member-typed text, so they are member-derived and may only go to a provider that has passed the privacy gate.
    /// </summary>
    public static AiDataClass Classify(AiCapability capability, bool hasUserText = false) => capability switch
    {
        AiCapability.Compare => hasUserText ? AiDataClass.MemberDerived : AiDataClass.PublicCatalog,
        _ => AiDataClass.MemberDerived,
    };
}
