using MovieTV.Web.Models.Catalog;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// Genre matching shared by the AI layer. TMDB names some TV genres as a pair ("Sci-Fi &amp; Fantasy", "Action &amp; Adventure"), so
/// such a name counts as both of its parts.
/// </summary>
internal static class AiGenres
{
    public static IEnumerable<string> Parts(string genre) =>
        genre.Split('&', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    public static bool Has(TitleSummary title, string wanted) =>
        title.Genres.Any(g => Parts(g).Contains(wanted, StringComparer.OrdinalIgnoreCase));
}
