using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;

namespace MovieTV.Web.Services.Catalog;

/// <summary>
/// Offline catalog used when no TMDB token is configured. It holds 11 well-known titles (taken from the original prototype's catalog)
/// keyed by their TMDB ids so ratings, reviews and watchlist entries created in sample mode stay valid after a token is added.
/// Everything returned from here is flagged IsSample and is shown to the user as sample data.
/// NOTE: the ids below must be checked against live TMDB once a token exists (see SampleCatalogVerificationTests).
/// </summary>
public class SampleCatalog
{
    public const int PageSize = 6; // small on purpose so pagination is visible with only 11 titles

    private record Row(int Id, MediaType Type, string Title, string Date, string[] Genres, string Overview, double Rating, int? Runtime, int? Seasons);

    private static readonly Row[] Rows =
    {
        new(27205, MediaType.Movie, "Inception", "2010-07-16", new[] { "Sci-Fi", "Action", "Thriller" }, "A thief who steals secrets through dream-sharing is offered a chance at redemption: plant an idea inside a target's mind.", 8.4, 148, null),
        new(157336, MediaType.Movie, "Interstellar", "2014-11-07", new[] { "Sci-Fi", "Adventure", "Drama" }, "With Earth dying, a former pilot leads a mission through a wormhole in search of a new home for humanity.", 8.5, 169, null),
        new(496243, MediaType.Movie, "Parasite", "2019-05-30", new[] { "Thriller", "Drama", "Comedy" }, "Greed and class discrimination threaten the newly formed relationship between a wealthy family and the destitute clan infiltrating their home.", 8.5, 132, null),
        new(278, MediaType.Movie, "The Shawshank Redemption", "1994-09-23", new[] { "Drama", "Crime" }, "Two imprisoned men bond over years, finding solace and eventual redemption through acts of common decency.", 8.7, 142, null),
        new(129, MediaType.Movie, "Spirited Away", "2001-07-20", new[] { "Animation", "Fantasy", "Adventure" }, "A sullen ten-year-old wanders into a world ruled by gods and witches and must work in a bathhouse to free her parents.", 8.5, 125, null),
        new(150540, MediaType.Movie, "Inside Out", "2015-06-19", new[] { "Animation", "Family", "Comedy" }, "After a move to a new city, eleven-year-old Riley's emotions, led by Joy and Sadness, struggle to guide her through a difficult change.", 7.9, 95, null),
        new(1396, MediaType.Tv, "Breaking Bad", "2008-01-20", new[] { "Crime", "Drama" }, "A high school chemistry teacher diagnosed with cancer turns to manufacturing methamphetamine to secure his family's future.", 8.9, null, 5),
        new(66732, MediaType.Tv, "Stranger Things", "2016-07-15", new[] { "Sci-Fi", "Mystery", "Drama" }, "When a boy vanishes, a small town uncovers secret experiments, terrifying forces and one strange little girl.", 8.6, null, 5),
        new(97546, MediaType.Tv, "Ted Lasso", "2020-08-14", new[] { "Comedy", "Drama" }, "An American football coach is hired to manage an English soccer club despite having no experience, and wins people over with optimism.", 8.4, null, 3),
        new(87108, MediaType.Tv, "Chernobyl", "2019-05-06", new[] { "Drama", "History" }, "A dramatization of the 1986 nuclear disaster and the sacrifices of those who contained its aftermath.", 8.7, null, 1),
        new(42009, MediaType.Tv, "Black Mirror", "2011-12-04", new[] { "Sci-Fi", "Drama", "Mystery" }, "An anthology series exploring a twisted, high-tech multiverse where humanity's greatest innovations collide with its darkest instincts.", 8.3, null, 7),
    };

    /// <summary>The (type, id) pairs held by the sample catalog.</summary>
    public static IReadOnlyList<(MediaType Type, int Id, string Title)> Keys => Rows.Select(r => (r.Type, r.Id, r.Title)).ToList();

    private static TitleSummary ToSummary(Row r) => new()
    {
        TmdbId = r.Id, MediaType = r.Type, Title = r.Title, ReleaseDate = r.Date, Year = int.Parse(r.Date[..4]),
        Overview = r.Overview, VoteAverage = r.Rating, VoteCount = null, Genres = r.Genres, IsSample = true,
    };

    public CatalogPage Browse(BrowseQuery q)
    {
        IEnumerable<Row> rows = Rows;
        if (q.Type is { } t) rows = rows.Where(r => r.Type == t);
        if (q.Genre is not null) rows = rows.Where(r => r.Genres.Contains(q.Genre, StringComparer.OrdinalIgnoreCase));
        if (q.Year is not null) rows = rows.Where(r => TmdbCatalog.InDecade(int.Parse(r.Date[..4]), q.Year));
        if (q.MinRating is { } min) rows = rows.Where(r => r.Rating >= min);

        var tokens = (q.Q ?? string.Empty).ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string Hay(Row r) => (r.Title + " " + string.Join(' ', r.Genres) + " " + r.Overview).ToLowerInvariant();
        if (tokens.Length > 0) rows = rows.Where(r => tokens.All(w => Hay(r).Contains(w)));

        int Relevance(Row r) => tokens.Sum(w => r.Title.StartsWith(w, StringComparison.OrdinalIgnoreCase) ? 60 : r.Title.Contains(w, StringComparison.OrdinalIgnoreCase) ? 40 : 10);
        var ordered = q.Sort switch
        {
            "relevance" => rows.OrderByDescending(Relevance).ThenByDescending(r => r.Rating),
            "top" => rows.OrderByDescending(r => r.Rating),
            "newest" => rows.OrderByDescending(r => r.Date, StringComparer.Ordinal),
            "oldest" => rows.OrderBy(r => r.Date, StringComparer.Ordinal),
            "az" => rows.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase),
            _ => rows.OrderByDescending(r => r.Rating).ThenBy(r => r.Title, StringComparer.Ordinal), // "popular": sample titles have no vote counts
        };

        var all = ordered.ToList();
        var totalPages = (int)Math.Ceiling(all.Count / (double)PageSize);
        var page = all.Skip((q.Page - 1) * PageSize).Take(PageSize).Select(ToSummary).ToList();
        return new CatalogPage(new PagedResult<TitleSummary>(page, q.Page, totalPages, all.Count), CatalogSource.Sample,
            "Sample data: no TMDB access token is configured, so only 11 sample titles are shown. Add a token to browse the real TMDB catalog.");
    }

    public TitleDetails? GetDetails(MediaType type, int id)
    {
        var r = Rows.FirstOrDefault(x => x.Type == type && x.Id == id);
        if (r is null) return null;
        var s = ToSummary(r);
        return new TitleDetails
        {
            TmdbId = s.TmdbId, MediaType = s.MediaType, Title = s.Title, Year = s.Year, ReleaseDate = s.ReleaseDate,
            Overview = s.Overview, VoteAverage = s.VoteAverage, Genres = s.Genres, IsSample = true,
            RuntimeMinutes = r.Runtime, Seasons = r.Seasons, Source = CatalogSource.Sample,
        };
    }
}
