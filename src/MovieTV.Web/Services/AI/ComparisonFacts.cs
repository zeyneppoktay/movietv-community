using System.Globalization;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Community;

namespace MovieTV.Web.Services.AI;

/// <summary>The factual part of a comparison: which titles, and what the catalog says about each.</summary>
public record ComparisonFacts(IReadOnlyList<ComparisonColumn> Columns, IReadOnlyList<ComparisonRow> Rows, IReadOnlyList<string> SharedGenres);

/// <summary>
/// Builds comparison facts on the server from catalog records (<see cref="TitleDetails"/> fetched by <c>ICandidateCatalog</c>) and from
/// the community's ratings in this site's own database. This is the only place comparison facts come from: <see cref="GuardedAIService"/>
/// discards whatever rows, columns or shared genres a provider returns and uses these, so a provider can write text about the facts but
/// can never invent or overwrite a genre, a date, a runtime, a rating or a name. Pure and deterministic.
/// <para>
/// <b>Missing data</b> is never shown as zero: a value TMDB does not have is "Not available" (and the row says so in
/// <see cref="ComparisonRow.Available"/>); a title with no votes is "Not rated"; a budget or revenue of 0 (TMDB's way of saying
/// "unknown") never reaches this class.
/// </para>
/// <para>
/// <b>Winners</b> are only named for metrics that are comparable: a TMDB score when every title has at least
/// <see cref="AiLimits.MinVotesForComparison"/> votes, a community rating when every title has at least
/// <see cref="AiLimits.MinCommunityRatings"/> ratings, revenue when it is known for all. Length, budget, release date and everything else
/// never produce a "better" title, and nothing ever produces an overall winner. TMDB's 10-point score and the community's 5-star rating
/// are separate rows and are never mixed.
/// </para>
/// </summary>
public static class ComparisonFactsBuilder
{
    public const string NotAvailable = "Not available";
    public const string NotRated = "Not rated";
    public const string NoCommunityRatings = "No ratings yet";
    private const int MaxStoryLength = 280;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static ComparisonFacts Build(IReadOnlyList<TitleDetails> titles, IReadOnlyList<CommunityRatingDto?>? community = null)
    {
        var columns = titles.Select(t => new ComparisonColumn(t.TmdbId, t.MediaType, t.Title)).ToList();
        var isTv = titles.Count > 0 && titles[0].MediaType == MediaType.Tv;
        var rows = new List<ComparisonRow>();

        // Scalar rows: the text is the fact; "Available" says whether TMDB had one.
        void Scalar(string key, string group, string attribute, Func<TitleDetails, string?> value, bool optional = false, bool always = true)
        {
            var raw = titles.Select(value).ToList();
            var available = raw.Select(v => !string.IsNullOrWhiteSpace(v)).ToList();
            if (optional && !available.Any(a => a)) return;
            rows.Add(Make(titles, key, group, attribute, raw.Select(v => string.IsNullOrWhiteSpace(v) ? NotAvailable : v!).ToList(), available));
        }

        // List rows: the items are compared as sets, so the row can report what the titles share.
        void Listed(string key, string group, string attribute, Func<TitleDetails, IReadOnlyList<string>> items, Func<TitleDetails, string?>? display = null, bool optional = false)
        {
            var lists = titles.Select(t => (IReadOnlyList<string>)items(t).Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim()).ToList()).ToList();
            var available = lists.Select(l => l.Count > 0).ToList();
            if (optional && !available.Any(a => a)) return;
            var text = titles.Select((t, i) => available[i] ? (display?.Invoke(t) ?? string.Join(", ", lists[i])) : NotAvailable).ToList();
            rows.Add(Make(titles, key, group, attribute, text, available, lists));
        }

        // ---- basics ----
        rows.Add(Make(titles, "type", "basics", "Type", titles.Select(t => t.MediaType.Label()).ToList(), titles.Select(_ => true).ToList()));
        Scalar("release", "basics", "Release date", t => ReleaseOf(t));
        Listed("genres", "basics", "Genres", t => t.Genres);
        Scalar("length", "basics", "Length", LengthOf);
        if (isTv) Scalar("episode_length", "basics", "Episode length", t => t.RuntimeMinutes is > 0 and var m ? $"{m} min" : null, optional: true);
        Scalar("status", "basics", "Status", t => string.IsNullOrWhiteSpace(t.Status) ? null : t.Status!.Trim(), optional: true);

        // ---- ratings: two different scales, two different rows ----
        rows.Add(ScoreRow(titles));
        if (community is not null) rows.Add(CommunityRow(titles, community));

        // ---- production ----
        Listed("production", "production", "Production companies", t => t.ProductionCompanies, optional: true);
        if (isTv) Listed("networks", "production", "Networks", t => t.Networks, optional: true);
        else
        {
            Scalar("budget", "production", "Budget", t => t.Budget is > 0 and var b ? Money(b) : null, optional: true);
            rows.AddRange(RevenueRow(titles));
        }

        // ---- people ----
        Scalar("credits", "people", "Credits", t => string.IsNullOrWhiteSpace(t.CreditLine) ? null : t.CreditLine!);
        Listed("cast", "people", "Top cast", t => t.Cast.Select(c => c.Name).Take(8).ToList(), t => string.Join(", ", t.Cast.Take(3).Select(c => c.Name)));

        // ---- story ----
        Scalar("story", "story", "Story", t => string.IsNullOrWhiteSpace(t.Overview) ? null : Shorten(t.Overview.Trim(), MaxStoryLength));

        var parts = titles.Select(t => t.Genres.SelectMany(AiGenres.Parts).Distinct(StringComparer.OrdinalIgnoreCase).ToList()).ToList();
        var shared = parts.Count == 0 ? new List<string>() : parts[0].Where(g => parts.All(p => p.Contains(g, StringComparer.OrdinalIgnoreCase))).ToList();
        return new ComparisonFacts(columns, rows, shared);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // rows with comparability rules
    // ---------------------------------------------------------------------------------------------------------------------------
    private static ComparisonRow ScoreRow(IReadOnlyList<TitleDetails> titles)
    {
        var values = titles.Select(ScoreOf).ToList();
        var available = titles.Select(HasScore).ToList();
        var row = Make(titles, "tmdb_score", "ratings", "TMDB score", values, available);
        // Comparable only if every title has a score backed by enough votes.
        if (!available.All(a => a)) return row with { Note = Join(row.Note, "Not every title has a TMDB score, so no score is called higher.") };
        if (titles.Any(t => (t.VoteCount ?? 0) < AiLimits.MinVotesForComparison))
            return row with { Note = Join(row.Note, $"Too few TMDB votes (under {AiLimits.MinVotesForComparison}) for a reliable comparison, so no score is called higher.") };
        return WithLeader(row, titles.Select(t => (double?)t.VoteAverage).ToList(), "Higher TMDB score");
    }

    private static ComparisonRow CommunityRow(IReadOnlyList<TitleDetails> titles, IReadOnlyList<CommunityRatingDto?> community)
    {
        var values = new List<string>(); var available = new List<bool>();
        foreach (var c in community)
        {
            var has = c is { Count: > 0, Average: not null };
            available.Add(has);
            values.Add(!has ? NoCommunityRatings
                : $"{c!.Average!.Value.ToString("0.0", Inv)}/5 ({c.Count} rating{(c.Count == 1 ? "" : "s")}" + (c.SampleCount > 0 ? $"; {c.SampleCount} sample not counted" : "") + ")");   // Count and Average are real members only
        }
        var row = Make(titles, "community_rating", "ratings", "Community rating", values, available);
        if (!available.All(a => a)) return row with { Note = Join(row.Note, "Not every title has community ratings on this site, so none is called higher.") };
        if (community.Any(c => c!.Count < AiLimits.MinCommunityRatings))
            return row with { Note = Join(row.Note, $"Fewer than {AiLimits.MinCommunityRatings} community ratings for at least one title: too few to compare.") };
        return WithLeader(row, community.Select(c => c!.Average).ToList(), "Higher community rating");
    }

    private static IEnumerable<ComparisonRow> RevenueRow(IReadOnlyList<TitleDetails> titles)
    {
        var values = titles.Select(t => t.Revenue is > 0 and var r ? Money(r) : NotAvailable).ToList();
        var available = titles.Select(t => t.Revenue is > 0).ToList();
        if (!available.Any(a => a)) yield break;
        var row = Make(titles, "revenue", "production", "Revenue", values, available);
        yield return available.All(a => a) ? WithLeader(row, titles.Select(t => (double?)t.Revenue).ToList(), "Higher revenue") : row;
    }

    /// <summary>Marks the title with the strictly highest value. A tie names nobody.</summary>
    private static ComparisonRow WithLeader(ComparisonRow row, IReadOnlyList<double?> numbers, string label)
    {
        var max = numbers.Max();
        var tops = numbers.Select((n, i) => (n, i)).Where(x => x.n == max).Select(x => x.i).ToList();
        return tops.Count == 1 ? row with { Leader = tops[0], LeaderLabel = label } : row with { Note = Join(row.Note, "The values are equal, so none is called higher.") };
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // relation: how the titles that HAVE data compare
    // ---------------------------------------------------------------------------------------------------------------------------
    private static ComparisonRow Make(IReadOnlyList<TitleDetails> titles, string key, string group, string attribute, IReadOnlyList<string> values,
        IReadOnlyList<bool> available, IReadOnlyList<IReadOnlyList<string>>? lists = null)
    {
        var have = Enumerable.Range(0, titles.Count).Where(i => available[i]).ToList();
        string relation; IReadOnlyList<string>? shared = null; string? note = null;

        if (have.Count == 0) relation = "unavailable";
        else if (have.Count == 1 && titles.Count > 1) { relation = "partial"; note = $"Only “{titles[have[0]].Title}” has this information."; }
        else if (lists is not null)
        {
            var sets = have.Select(i => lists[i].ToList()).ToList();
            var common = sets[0].Where(x => sets.All(s => s.Contains(x, StringComparer.OrdinalIgnoreCase))).ToList();
            shared = common;
            var identical = sets.All(s => s.Count == common.Count);
            relation = identical ? "same" : common.Count > 0 ? "overlap" : "differs";
        }
        else relation = have.Select(i => values[i]).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? "same" : "differs";

        if (have.Count is > 1 && have.Count < titles.Count)
            note = Join(note, "Not available for " + string.Join(", ", Enumerable.Range(0, titles.Count).Where(i => !available[i]).Select(i => $"“{titles[i].Title}”")) + ".");
        return new ComparisonRow(attribute, values, key, group, relation, available, shared, null, null, note);
    }

    private static string Join(string? a, string b) => string.IsNullOrEmpty(a) ? b : a + " " + b;

    // ---------------------------------------------------------------------------------------------------------------------------
    // formatting
    // ---------------------------------------------------------------------------------------------------------------------------
    private static string? ReleaseOf(TitleDetails t) =>
        !string.IsNullOrWhiteSpace(t.ReleaseDate) ? t.ReleaseDate : t.Year?.ToString(Inv);

    private static string? LengthOf(TitleDetails t)
    {
        if (t.MediaType == MediaType.Movie) return t.RuntimeMinutes is > 0 and var m ? $"{m} min" : null;
        if (t.Seasons is not > 0) return null;                                          // null or 0 seasons is "unknown", not a length
        var s = t.Seasons.Value;
        return $"{s} season{(s == 1 ? "" : "s")}" + (t.Episodes is > 0 and var e ? $" · {e} episodes" : "");
    }

    /// <summary>A score exists only if TMDB reports a positive average. 0 (or no value) means "not rated", never a score of zero.</summary>
    private static bool HasScore(TitleDetails t) => t.VoteAverage is > 0;

    /// <summary>The TMDB score on its own 10-point scale. It is never mixed with the community's 5-star rating.</summary>
    private static string ScoreOf(TitleDetails t) =>
        HasScore(t) ? $"{t.VoteAverage!.Value.ToString("0.0", Inv)}/10" + (t.VoteCount is > 0 ? $" ({t.VoteCount.Value.ToString("N0", Inv)} votes)" : "") : NotRated;

    private static string Money(long dollars) =>
        dollars >= 1_000_000_000 ? $"${(dollars / 1_000_000_000d).ToString("0.##", Inv)} billion"
        : dollars >= 1_000_000 ? $"${(dollars / 1_000_000d).ToString("0.#", Inv)} million"
        : $"${dollars.ToString("N0", Inv)}";

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";

    /// <summary>A plain, fact-only summary written by the server. It replaces an AI summary that could not be verified.</summary>
    public static string NeutralSummary(ComparisonFacts facts)
    {
        var kind = facts.Columns.Count > 0 && facts.Columns[0].MediaType == MediaType.Tv ? "TV series" : "films";
        var text = $"Compared {facts.Columns.Count} {kind}: {string.Join(", ", facts.Columns.Select(c => c.Title))}. ";
        text += facts.SharedGenres.Count > 0
            ? $"They share the genre{(facts.SharedGenres.Count == 1 ? "" : "s")} {string.Join(", ", facts.SharedGenres)}. "
            : "They do not share a genre. ";
        return text + "The table shows what TMDB and this site's community say; it does not rank the titles overall.";
    }
}
