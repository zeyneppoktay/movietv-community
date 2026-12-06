using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;

namespace MovieTV.Web.Models.AI;

/// <summary>A reference to a catalog title. A TMDB id means nothing without its media type: id 603 is both a film and a TV series.</summary>
public record CandidateRef(int TmdbId, MediaType MediaType);

/// <summary>
/// Candidate titles for the AI, produced only by <c>ICandidateCatalog</c> from the catalog layer: every item is a real catalog
/// record (TMDB, or the labelled sample catalog when no token is configured), unique per (id, media type), in a deterministic order.
/// Nothing the AI says can add to this list.
/// </summary>
/// <param name="Source">"tmdb" or "sample" (see <see cref="CatalogSource"/>). Sample candidates must be labelled as sample data.</param>
public record CandidateSet(IReadOnlyList<TitleSummary> Items, string Source, string? Notice)
{
    public bool IsSample => Source == CatalogSource.Sample;
    public bool IsEmpty => Items.Count == 0;

    public TitleSummary? Find(int tmdbId, MediaType mediaType) =>
        Items.FirstOrDefault(t => t.TmdbId == tmdbId && t.MediaType == mediaType);
}

/// <summary>An AI recommendation joined with the catalog record it points to. Everything shown to the user comes from <see cref="Title"/>.</summary>
public record GroundedRecommendation(AiRecommendation Recommendation, TitleSummary Title);
