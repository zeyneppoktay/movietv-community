using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Services.Catalog;

/// <summary>
/// TMDB genre ids (stable, documented by TMDB) mapped to the genre names used by the original prototype's filter.
/// Movies and TV use different genre vocabularies, so every lookup is per media type.
/// </summary>
public static class GenreMap
{
    public static readonly IReadOnlyList<string> UiGenres = new[]
    {
        "Action", "Adventure", "Animation", "Comedy", "Crime", "Documentary", "Drama", "Family", "Fantasy",
        "History", "Horror", "Music", "Mystery", "Romance", "Sci-Fi", "Thriller", "War",
    };

    private static readonly Dictionary<int, string> MovieNames = new()
    {
        [28] = "Action", [12] = "Adventure", [16] = "Animation", [35] = "Comedy", [80] = "Crime", [99] = "Documentary",
        [18] = "Drama", [10751] = "Family", [14] = "Fantasy", [36] = "History", [27] = "Horror", [10402] = "Music",
        [9648] = "Mystery", [10749] = "Romance", [878] = "Sci-Fi", [10770] = "TV Movie", [53] = "Thriller",
        [10752] = "War", [37] = "Western",
    };

    private static readonly Dictionary<int, string> TvNames = new()
    {
        [10759] = "Action & Adventure", [16] = "Animation", [35] = "Comedy", [80] = "Crime", [99] = "Documentary",
        [18] = "Drama", [10751] = "Family", [10762] = "Kids", [9648] = "Mystery", [10763] = "News", [10764] = "Reality",
        [10765] = "Sci-Fi & Fantasy", [10766] = "Soap", [10767] = "Talk", [10768] = "War & Politics", [37] = "Western",
    };

    // UI genre -> TMDB genre id for each media type. A missing entry means the genre does not exist for that type.
    private static readonly Dictionary<string, int> MovieIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Action"] = 28, ["Adventure"] = 12, ["Animation"] = 16, ["Comedy"] = 35, ["Crime"] = 80, ["Documentary"] = 99,
        ["Drama"] = 18, ["Family"] = 10751, ["Fantasy"] = 14, ["History"] = 36, ["Horror"] = 27, ["Music"] = 10402,
        ["Mystery"] = 9648, ["Romance"] = 10749, ["Sci-Fi"] = 878, ["Thriller"] = 53, ["War"] = 10752,
    };

    private static readonly Dictionary<string, int> TvIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Action"] = 10759, ["Adventure"] = 10759, ["Animation"] = 16, ["Comedy"] = 35, ["Crime"] = 80, ["Documentary"] = 99,
        ["Drama"] = 18, ["Family"] = 10751, ["Fantasy"] = 10765, ["Mystery"] = 9648, ["Sci-Fi"] = 10765, ["War"] = 10768,
    };

    public static string Name(MediaType type, int id) =>
        (type == MediaType.Movie ? MovieNames : TvNames).TryGetValue(id, out var n) ? n : "Other";

    public static int? IdFor(MediaType type, string uiGenre) =>
        (type == MediaType.Movie ? MovieIds : TvIds).TryGetValue(uiGenre, out var id) ? id : null;

    public static bool Matches(MediaType type, string uiGenre, IEnumerable<int> genreIds) =>
        IdFor(type, uiGenre) is { } id && genreIds.Contains(id);
}
