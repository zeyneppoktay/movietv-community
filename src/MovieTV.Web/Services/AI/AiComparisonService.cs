using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Community;
using MovieTV.Web.Services.Catalog;
using MovieTV.Web.Services.Community;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// Movie &amp; TV Comparison, end to end, in the same grounded order as the other AI Discovery features: the catalog supplies the facts,
/// the database supplies the community's ratings, the AI (through <see cref="IAIService"/> and its guard) only explains them, and
/// everything shown comes from those records. Controllers call this and never talk to a provider or to TMDB themselves.
/// </summary>
public interface IAiComparisonService
{
    /// <summary>
    /// Compares 2 or 3 films, or 2 or 3 TV series. Throws <see cref="AiRequestException"/> for an invalid request (wrong count, repeated
    /// title, unknown title, a film mixed with a series, a question that is too long) and <see cref="TmdbUnavailableException"/> when
    /// TMDB is down and a title is not cached.
    /// </summary>
    Task<ComparisonResultDto> CompareAsync(IReadOnlyList<CandidateRef>? titles, string? question, CancellationToken ct = default);
}

public sealed class AiComparisonService : IAiComparisonService
{
    private readonly IAIService _ai;
    private readonly ICandidateCatalog _candidates;
    private readonly ICommunityService _community;
    private readonly ICatalogService _catalog;
    private readonly TmdbImageUrls _images;

    public AiComparisonService(IAIService ai, ICandidateCatalog candidates, ICommunityService community, ICatalogService catalog, TmdbImageUrls images)
    {
        _ai = ai; _candidates = candidates; _community = community; _catalog = catalog; _images = images;
    }

    public async Task<ComparisonResultDto> CompareAsync(IReadOnlyList<CandidateRef>? titles, string? question, CancellationToken ct = default)
    {
        if (question is { } q && q.Trim().Length > AiLimits.MaxCompareQuestionLength)
            throw new AiRequestException($"Your question can be at most {AiLimits.MaxCompareQuestionLength} characters.");

        // 1. Real catalog records for exactly the requested titles (validated: count, repeats, unknown ids, film/series mix). Cached by the catalog layer.
        var request = await _candidates.BuildComparisonRequestAsync(titles, ct);

        // 2. The community's ratings, calculated from this site's own database (count included, sample ratings flagged).
        var community = new List<CommunityRatingDto?>();
        foreach (var t in request.Titles) community.Add(await _community.GetRatingAsync(t.MediaType, t.TmdbId, ct));
        request = request with { Community = community, Question = string.IsNullOrWhiteSpace(question) ? null : question.Trim() };

        // 3. The AI explains the facts. The guard rebuilds the facts itself and checks every sentence against them.
        var response = await _ai.CompareAsync(request, ct);

        // 4. Everything shown comes from the catalog records and the facts, never from the provider.
        var sample = request.Titles.Any(t => t.Source == CatalogSource.Sample);
        var labels = response.Rows.Where(r => !string.IsNullOrEmpty(r.Key)).ToDictionary(r => r.Key, r => r.Attribute, StringComparer.OrdinalIgnoreCase);
        return new ComparisonResultDto(
            new AiProviderDto(response.Provider.Name, response.Provider.IsMock, response.Provider.Label),
            request.Titles[0].MediaType.ToSlug(),
            request.Titles.Select(t => AiCards.ToCard(t, _images)).ToList(),
            response.Rows.Select(r => new ComparisonRowDto(
                r.Key, r.Group, r.Attribute, r.Values, r.Available ?? r.Values.Select(_ => true).ToList(), r.Relation,
                r.SharedItems ?? Array.Empty<string>(), r.Leader, r.LeaderLabel, r.Note)).ToList(),
            response.SharedGenres,
            new ComparisonAnalysisDto(
                response.Summary,
                (response.Insights ?? Array.Empty<ComparisonInsight>()).Select(i => new ComparisonInsightDto(i.Kind, i.Text, i.Basis.Select(b => new ComparisonBasisDto(b, labels.GetValueOrDefault(b, b))).ToList())).ToList(),
                response.Answer, request.CleanQuestion, response.Notice),
            sample ? CatalogSource.Sample : CatalogSource.Tmdb, sample,
            sample ? "Sample data: no TMDB access token is configured, so only the 11 sample titles can be compared." : null);
    }
}
