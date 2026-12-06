using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Models.Catalog;

public static class CatalogSource
{
    public const string Tmdb = "tmdb";
    public const string Sample = "sample";
}

public static class MediaTypeExtensions
{
    /// <summary>URL/JSON spelling of a media type: "movie" or "tv".</summary>
    public static string ToSlug(this MediaType t) => t == MediaType.Movie ? "movie" : "tv";

    public static string Label(this MediaType t) => t == MediaType.Movie ? "Film" : "TV series";

    /// <summary>The type as it reads inside a sentence: "film" / "films" and "TV series" (the same for one or many).</summary>
    public static string Noun(this MediaType t, bool plural = false) => t == MediaType.Movie ? (plural ? "films" : "film") : "TV series";

    public static bool TryParseSlug(string? s, out MediaType type)
    {
        switch (s?.Trim().ToLowerInvariant())
        {
            case "movie": type = MediaType.Movie; return true;
            case "tv": type = MediaType.Tv; return true;
            default: type = default; return false;
        }
    }
}

public class TitleSummary
{
    public int TmdbId { get; init; }
    public MediaType MediaType { get; init; }
    public string Title { get; init; } = string.Empty;
    public int? Year { get; init; }
    public string? PosterPath { get; init; }
    public string? Overview { get; init; }

    /// <summary>TMDB vote average on a 0-10 scale (null when unrated).</summary>
    public double? VoteAverage { get; init; }
    public int? VoteCount { get; init; }

    public IReadOnlyList<int> GenreIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<string> Genres { get; init; } = Array.Empty<string>();
    public string? ReleaseDate { get; init; }
    public bool IsSample { get; init; }
}

public record CastMember(string Name, string? Character);

public class TitleDetails : TitleSummary
{
    public string? Tagline { get; init; }
    public string? BackdropPath { get; init; }
    public int? RuntimeMinutes { get; init; }
    public int? Seasons { get; init; }
    public int? Episodes { get; init; }
    public string? Status { get; init; }

    /// <summary>"Directed by ..." (movies) or "Created by ..." (TV).</summary>
    public string? CreditLine { get; init; }
    public IReadOnlyList<CastMember> Cast { get; init; } = Array.Empty<CastMember>();
    public string Source { get; init; } = CatalogSource.Tmdb;

    // Facts used by the comparison feature. They come from the same TMDB details response as everything above, so they cost no extra
    // API call. Empty or null always means "TMDB has no data for this title": a missing value is never turned into zero.
    public IReadOnlyList<string> Directors { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Creators { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> ProductionCompanies { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Networks { get; init; } = Array.Empty<string>();

    /// <summary>US dollars. TMDB reports 0 when the figure is unknown, which is mapped to null here.</summary>
    public long? Budget { get; init; }
    public long? Revenue { get; init; }
}

public record PagedResult<T>(IReadOnlyList<T> Items, int Page, int TotalPages, int TotalResults)
{
    public static PagedResult<T> Empty(int page = 1) => new(Array.Empty<T>(), page, 0, 0);
}

public record CatalogPage(PagedResult<TitleSummary> Result, string Source, string? Notice);

/// <summary>Validated browse/search request. Use <see cref="BrowseQuery.TryCreate"/> to build one from raw input.</summary>
public class BrowseQuery
{
    public const int MaxPage = 500; // TMDB does not serve pages beyond 500

    public static readonly IReadOnlyList<string> Years = new[] { "2020s", "2010s", "2000s", "1990s", "pre1990" };
    public static readonly IReadOnlyList<string> Sorts = new[] { "relevance", "popular", "top", "newest", "oldest", "az" };

    public string? Q { get; init; }
    public MediaType? Type { get; init; }
    public string? Genre { get; init; }
    public string? Year { get; init; }
    public double? MinRating { get; init; }
    public string Sort { get; init; } = "popular";
    public int Page { get; init; } = 1;

    public static bool TryCreate(string? q, string? type, string? genre, string? year, string? rating, string? sort, int? page, out BrowseQuery query, out string? error)
    {
        query = new BrowseQuery(); error = null;

        q = q?.Trim();
        if (q is { Length: > 80 }) { error = "The search text is too long (80 characters at most)."; return false; }
        if (string.IsNullOrEmpty(q)) q = null;

        MediaType? mt = null;
        if (!string.IsNullOrWhiteSpace(type))
        {
            if (!MediaTypeExtensions.TryParseSlug(type, out var parsed)) { error = "Type must be movie or tv."; return false; }
            mt = parsed;
        }

        string? g = null;
        if (!string.IsNullOrWhiteSpace(genre))
        {
            g = Services.Catalog.GenreMap.UiGenres.FirstOrDefault(x => x.Equals(genre.Trim(), StringComparison.OrdinalIgnoreCase));
            if (g is null) { error = "Unknown genre."; return false; }
        }

        string? y = null;
        if (!string.IsNullOrWhiteSpace(year))
        {
            y = Years.FirstOrDefault(x => x.Equals(year.Trim(), StringComparison.OrdinalIgnoreCase));
            if (y is null) { error = "Unknown release period."; return false; }
        }

        double? r = null;
        if (!string.IsNullOrWhiteSpace(rating))
        {
            if (!double.TryParse(rating, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var rv) || rv < 0 || rv > 10)
            { error = "Minimum rating must be a number from 0 to 10."; return false; }
            r = rv;
        }

        var s = string.IsNullOrWhiteSpace(sort) ? (q is null ? "popular" : "relevance") : sort.Trim().ToLowerInvariant();
        if (!Sorts.Contains(s)) { error = "Unknown sort order."; return false; }
        if (s == "relevance" && q is null) s = "popular";

        var p = page ?? 1;
        if (p < 1 || p > MaxPage) { error = $"Page must be between 1 and {MaxPage}."; return false; }

        query = new BrowseQuery { Q = q, Type = mt, Genre = g, Year = y, MinRating = r, Sort = s, Page = p };
        return true;
    }
}

/// <summary>Raised when TMDB cannot be reached or rejects the request and no cached copy exists.</summary>
public class TmdbUnavailableException : Exception
{
    public TmdbUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
}
