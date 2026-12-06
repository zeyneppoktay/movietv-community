using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Web.Services.AI;

/// <summary>The one way AI Discovery turns a catalog title into the card the Browse API also returns, so every page shows a title the same way.</summary>
internal static class AiCards
{
    public static TitleCardDto ToCard(TitleSummary t, TmdbImageUrls images) => new(
        t.TmdbId, t.MediaType.ToSlug(), t.Title, t.Year, images.Poster(t.PosterPath), Trim(t.Overview, 220),
        t.Genres.Take(3).ToList(), t.VoteAverage, t.VoteCount, $"/title/{t.MediaType.ToSlug()}/{t.TmdbId}", t.IsSample);

    private static string? Trim(string? s, int max) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
}
