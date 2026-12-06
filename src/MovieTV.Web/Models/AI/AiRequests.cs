using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Community;

namespace MovieTV.Web.Models.AI;

// Every request is built by the server from catalog and account data. None of them carries a user id, name or e-mail address:
// the AI only ever sees the signals it needs (titles, genres, ratings), never who the person is.

/// <summary>Mood &amp; Content Discovery. <see cref="Candidates"/> come from the catalog layer; the AI chooses among them and invents nothing.</summary>
public record MoodDiscoveryRequest(string? Prompt, MediaType? Type, IReadOnlyList<TitleSummary> Candidates, int MaxResults = AiLimits.DefaultMaxResults)
{
    /// <summary>The catalog's list before anything was removed for this member. It is what a cloud provider is shown. Null: nothing was removed.</summary>
    public IReadOnlyList<TitleSummary>? PublicCandidates { get; init; }

    public string? Validate() =>
        AiRules.ValidatePrompt(Prompt, AiLimits.MaxPromptLength, "Your request")
        ?? AiRules.ValidateMaxResults(MaxResults)
        ?? AiRules.ValidateCandidates(Candidates);
}

/// <summary>One title the member has interacted with. Genres are looked up from the catalog by the server.</summary>
public record TasteSignal(int TmdbId, MediaType MediaType, string Title, IReadOnlyList<string> Genres, double? Stars, bool Watched, bool HasReview);

/// <summary>The member's own ratings, watch history and genre preferences, with no personal identifiers.</summary>
public record TasteProfileInput(IReadOnlyList<TasteSignal> Signals, IReadOnlyList<string> FavoriteGenres, IReadOnlyList<string> AvoidGenres);

/// <summary>
/// Anonymous collaborative evidence for one candidate, computed on the server from other members' ratings: how many members with
/// similar rating patterns rated the title 4 stars or more, and how similar they are on average (0 to 1). It carries no user id,
/// name or rating of any individual, so neither a provider nor the browser can identify who the similar members are.
/// <see cref="SampleSupporters"/> counts the fictional demo members among the supporters, so they are never presented as real people.
/// </summary>
public record CollaborativeHint(int TmdbId, MediaType MediaType, int Supporters, double Similarity, int SampleSupporters);

/// <summary>Personalized Recommendations / Taste Profile Matching. <see cref="Collaborative"/> is optional: null or empty means content-based only.</summary>
public record PersonalizedRequest(TasteProfileInput Profile, IReadOnlyList<TitleSummary> Candidates, int MaxResults = AiLimits.DefaultMaxResults,
    IReadOnlyList<CollaborativeHint>? Collaborative = null)
{
    public string? Validate()
    {
        if (Profile is null) return "A taste profile is required.";
        if (Profile.Signals is null || Profile.FavoriteGenres is null || Profile.AvoidGenres is null) return "The taste profile is incomplete.";
        if (Profile.Signals.Count > AiLimits.MaxTasteSignals) return $"At most {AiLimits.MaxTasteSignals} history entries can be sent.";

        var seen = new HashSet<(int, MediaType)>();
        foreach (var s in Profile.Signals)
        {
            if (s is null || s.TmdbId <= 0 || string.IsNullOrWhiteSpace(s.Title) || s.Genres is null) return "Every history entry needs a TMDB id, a title and its genres.";
            if (s.Stars is { } st && !AiRules.IsValidStars(st)) return "Ratings must be from 0.5 to 5 stars in half-star steps.";
            if (!seen.Add((s.TmdbId, s.MediaType))) return "History entries must be unique per media type and id.";
        }
        return AiRules.ValidateMaxResults(MaxResults) ?? AiRules.ValidateCandidates(Candidates) ?? ValidateHints();
    }

    /// <summary>Every hint must describe a candidate that was sent, once, with sane numbers.</summary>
    private string? ValidateHints()
    {
        if (Collaborative is null) return null;
        var candidates = Candidates.Select(c => (c.TmdbId, c.MediaType)).ToHashSet();
        var seen = new HashSet<(int, MediaType)>();
        foreach (var h in Collaborative)
        {
            if (h is null || h.TmdbId <= 0 || !Enum.IsDefined(h.MediaType)) return "Every collaborative hint needs a TMDB id and a media type.";
            if (h.Supporters < 1 || h.SampleSupporters < 0 || h.SampleSupporters > h.Supporters || !(h.Similarity > 0 && h.Similarity <= 1))
                return "Collaborative hints must have at least one supporter and a similarity above 0 and at most 1.";
            var real = h.Supporters - h.SampleSupporters;
            if (real > 0 && real < AiLimits.MinRealSupporters)
                return $"A collaborative hint needs at least {AiLimits.MinRealSupporters} real members (or only demo sample members), so no single member can be identified.";
            if (!candidates.Contains((h.TmdbId, h.MediaType))) return "A collaborative hint must refer to one of the candidate titles.";
            if (!seen.Add((h.TmdbId, h.MediaType))) return "Collaborative hints must be unique per media type and id.";
        }
        return null;
    }
}

/// <summary>
/// Movie &amp; TV Comparison. The titles are full catalog records, so every compared fact comes from the catalog. <see cref="Community"/>
/// (optional, one entry per title, in the same order) holds the community's star ratings calculated from this site's own database;
/// <see cref="Question"/> is an optional natural-language question about the titles. Films are compared with films and series with
/// series only: runtime, seasons, networks and budget do not mean the same thing across the two.
/// </summary>
public record ComparisonRequest(IReadOnlyList<TitleDetails> Titles, IReadOnlyList<CommunityRatingDto?>? Community = null, string? Question = null)
{
    public string? Validate()
    {
        if (Titles is null) return "Choose the titles to compare.";
        if (Titles.Count < AiLimits.MinCompareTitles || Titles.Count > AiLimits.MaxCompareTitles)
            return $"Compare from {AiLimits.MinCompareTitles} to {AiLimits.MaxCompareTitles} titles.";
        var seen = new HashSet<(int, MediaType)>();
        foreach (var t in Titles)
        {
            if (t is null || t.TmdbId <= 0 || string.IsNullOrWhiteSpace(t.Title)) return "Every title needs a TMDB id and a title.";
            if (!seen.Add((t.TmdbId, t.MediaType))) return "Each title can be compared only once.";
        }
        if (Titles.Select(t => t.MediaType).Distinct().Count() > 1) return "Compare films with films, or TV series with TV series.";
        if (Community is not null && Community.Count != Titles.Count) return "The community ratings must match the compared titles.";
        if (Question is { } q && q.Trim().Length > AiLimits.MaxCompareQuestionLength) return $"Your question can be at most {AiLimits.MaxCompareQuestionLength} characters.";
        return null;
    }

    /// <summary>The question with surrounding spaces removed, or null when there is none.</summary>
    public string? CleanQuestion => string.IsNullOrWhiteSpace(Question) ? null : Question.Trim();
}

public enum ChatRole { User = 0, Assistant = 1 }

public record ChatMessage(ChatRole Role, string Text);

/// <summary>AI Chat. History is capped, and suggestions can only come from <see cref="Candidates"/>.</summary>
public record ChatRequest(string? Message, IReadOnlyList<ChatMessage>? History, IReadOnlyList<TitleSummary> Candidates, int MaxSuggestions = 5)
{
    public string? Validate()
    {
        var error = AiRules.ValidatePrompt(Message, AiLimits.MaxChatMessageLength, "Your message");
        if (error is not null) return error;

        if (History is { } h)
        {
            if (h.Count > AiLimits.MaxChatHistory) return $"The conversation can hold at most {AiLimits.MaxChatHistory} earlier messages.";
            foreach (var m in h)
            {
                if (m is null || !Enum.IsDefined(m.Role)) return "Every earlier message needs a valid sender.";
                var he = AiRules.ValidatePrompt(m.Text, AiLimits.MaxChatMessageLength, "An earlier message");
                if (he is not null) return he;
            }
        }
        return AiRules.ValidateMaxResults(MaxSuggestions) ?? AiRules.ValidateCandidates(Candidates);
    }
}
