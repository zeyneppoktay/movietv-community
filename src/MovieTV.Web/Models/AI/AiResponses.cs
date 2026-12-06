using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Models.AI;

// Every response names its provider. A screen must show it ("Demo AI" for the mock) next to any AI-produced text.

public record MoodDiscoveryResponse(AiProviderInfo Provider, MoodIntent Interpretation, IReadOnlyList<AiRecommendation> Recommendations, string? Notice);

/// <summary>How much the profile could support. When <see cref="Sufficient"/> is false no recommendations (and no percentages) are produced.</summary>
public record TasteSummary(int SignalCount, bool Sufficient, IReadOnlyList<string> TopGenres);

public record PersonalizedResponse(AiProviderInfo Provider, TasteSummary Taste, IReadOnlyList<AiRecommendation> Recommendations, string? Notice);

public record ComparisonColumn(int TmdbId, MediaType MediaType, string Title);

/// <summary>
/// One attribute across all compared titles, built on the server from catalog records. <see cref="Values"/> follows the order of the
/// response's columns and is always text ("Not available" when TMDB has no data, never a made-up zero).
/// </summary>
/// <param name="Key">Stable machine name of the row (for example "tmdb_score"); AI insights cite rows by this key.</param>
/// <param name="Group">basics, ratings, production, people or story.</param>
/// <param name="Relation">same, overlap, differs, partial (only one title has data) or unavailable. Computed over the titles that have data.</param>
/// <param name="Available">Per title: does TMDB (or the database) have a value?</param>
/// <param name="SharedItems">For list rows (genres, cast, companies): the items every title with data has in common.</param>
/// <param name="Leader">Index of the title with the higher value, only for metrics that are comparable (see the rules in <c>ComparisonFactsBuilder</c>).</param>
/// <param name="Note">Why a row could not be compared fully (for example too few votes), or which titles lack data.</param>
public record ComparisonRow(
    string Attribute, IReadOnlyList<string> Values,
    string Key = "", string Group = "", string Relation = "", IReadOnlyList<bool>? Available = null,
    IReadOnlyList<string>? SharedItems = null, int? Leader = null, string? LeaderLabel = null, string? Note = null);

/// <summary>An AI observation. It must cite the facts it rests on (<see cref="Basis"/>: row keys); the guard rejects one that does not.</summary>
/// <param name="Kind">similarity, difference or tradeoff.</param>
public record ComparisonInsight(string Kind, string Text, IReadOnlyList<string> Basis);

/// <param name="Insights">Optional. Observations the provider drew from the facts.</param>
/// <param name="Answer">Optional. The answer to the member's question, from the supplied facts only.</param>
/// <param name="Notice">Optional. For example "not enough information"; or set by the guard when it removed unsupported text.</param>
public record ComparisonResponse(
    AiProviderInfo Provider, IReadOnlyList<ComparisonColumn> Columns, IReadOnlyList<ComparisonRow> Rows,
    IReadOnlyList<string> SharedGenres, string Summary,
    IReadOnlyList<ComparisonInsight>? Insights = null, string? Answer = null, string? Notice = null);

public record ChatResponse(AiProviderInfo Provider, string Reply, IReadOnlyList<AiRecommendation> Suggestions);
