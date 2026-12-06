using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Options;

namespace MovieTV.Web.Services.Catalog;

/// <summary>Real catalog backed by TMDB. Maps TMDB JSON to our own models; media types stay separate throughout.</summary>
public class TmdbCatalog
{
    private readonly ITmdbClient _client;
    private readonly TmdbOptions _opt;

    public TmdbCatalog(ITmdbClient client, IOptions<TmdbOptions> opt)
    {
        _client = client; _opt = opt.Value;
    }

    private TimeSpan ListTtl => TimeSpan.FromMinutes(_opt.ListCacheMinutes);
    private TimeSpan DetailsTtl => TimeSpan.FromHours(_opt.DetailsCacheHours);

    // ------------------------------------------------------------------ browse / search
    public async Task<CatalogPage> BrowseAsync(BrowseQuery q, CancellationToken ct)
    {
        var types = q.Type is { } t ? new[] { t } : new[] { MediaType.Movie, MediaType.Tv };
        string? notice = null;

        if (q.Genre is not null)
        {
            var applicable = types.Where(x => GenreMap.IdFor(x, q.Genre) is not null).ToArray();
            if (applicable.Length == 0)
                return new CatalogPage(PagedResult<TitleSummary>.Empty(q.Page), CatalogSource.Tmdb,
                    $"The genre “{q.Genre}” does not exist for {(types.Length == 1 ? types[0].Noun(plural: true) : "films or TV series")} on TMDB.");
            if (applicable.Length < types.Length)
                notice = $"“{q.Genre}” is a film genre only, so TV series are not included.";
            types = applicable;
        }

        PagedResult<TitleSummary> result = string.IsNullOrEmpty(q.Q)
            ? await DiscoverAsync(q, types, ct)
            : await SearchAsync(q, types, ct);

        return new CatalogPage(result, CatalogSource.Tmdb, notice);
    }

    private async Task<PagedResult<TitleSummary>> DiscoverAsync(BrowseQuery q, MediaType[] types, CancellationToken ct)
    {
        var pages = await Task.WhenAll(types.Select(async type =>
        {
            var json = await _client.GetAsync($"discover/{type.ToSlug()}", DiscoverParams(q, type), ListTtl, ct);
            return (type, json);
        }));

        var items = new List<TitleSummary>();
        int totalPages = 0, totalResults = 0;
        foreach (var (type, json) in pages)
        {
            if (json is not { } root) continue;
            items.AddRange(ReadResults(root, type));
            totalPages = Math.Max(totalPages, Int(root, "total_pages") ?? 0);
            totalResults += Int(root, "total_results") ?? 0;
        }
        return new PagedResult<TitleSummary>(Order(items, q), q.Page, Math.Min(totalPages, BrowseQuery.MaxPage), totalResults);
    }

    private async Task<PagedResult<TitleSummary>> SearchAsync(BrowseQuery q, MediaType[] types, CancellationToken ct)
    {
        var items = new List<TitleSummary>();
        int totalPages = 0, totalResults = 0;

        // Both types: the multi-search endpoint returns movies and TV (and people, which we drop) in one ranked list.
        var path = types.Length == 2 ? "search/multi" : $"search/{types[0].ToSlug()}";
        var json = await _client.GetAsync(path, new Dictionary<string, string?> { ["query"] = q.Q, ["page"] = q.Page.ToString(CultureInfo.InvariantCulture) }, ListTtl, ct);
        if (json is { } root)
        {
            totalPages = Math.Min(Int(root, "total_pages") ?? 0, BrowseQuery.MaxPage);
            totalResults = Int(root, "total_results") ?? 0;
            if (root.TryGetProperty("results", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var e in arr.EnumerateArray())
                {
                    var type = types.Length == 1 ? types[0]
                        : Str(e, "media_type") switch { "movie" => MediaType.Movie, "tv" => MediaType.Tv, _ => (MediaType?)null } ?? default;
                    if (types.Length == 2 && Str(e, "media_type") is not ("movie" or "tv")) continue;
                    items.Add(MapSummary(e, type));
                }
        }

        // TMDB's search endpoints cannot filter by genre/year/rating, so those narrow the current page of results.
        IEnumerable<TitleSummary> filtered = items;
        if (q.Genre is not null) filtered = filtered.Where(i => GenreMap.Matches(i.MediaType, q.Genre, i.GenreIds));
        if (q.Year is not null) filtered = filtered.Where(i => i.Year is { } y && InDecade(y, q.Year));
        if (q.MinRating is { } min) filtered = filtered.Where(i => (i.VoteAverage ?? 0) >= min);
        return new PagedResult<TitleSummary>(Order(filtered.ToList(), q), q.Page, totalPages, totalResults);
    }

    private Dictionary<string, string?> DiscoverParams(BrowseQuery q, MediaType type)
    {
        var movie = type == MediaType.Movie;
        var dateField = movie ? "primary_release_date" : "first_air_date";
        var p = new Dictionary<string, string?> { ["page"] = q.Page.ToString(CultureInfo.InvariantCulture) };

        switch (q.Sort)
        {
            case "top": p["sort_by"] = "vote_average.desc"; p["vote_count.gte"] = "300"; break;
            case "newest": p["sort_by"] = dateField + ".desc"; p[dateField + ".lte"] = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); p["vote_count.gte"] = "20"; break;
            case "oldest": p["sort_by"] = dateField + ".asc"; p["vote_count.gte"] = "100"; break;
            default: p["sort_by"] = "popularity.desc"; break; // "popular" and "az" (A-Z orders within the page)
        }
        if (q.Genre is not null && GenreMap.IdFor(type, q.Genre) is { } gid) p["with_genres"] = gid.ToString(CultureInfo.InvariantCulture);
        if (q.Year is not null)
        {
            var (from, to) = DecadeRange(q.Year);
            if (from is not null) p[dateField + ".gte"] = from;
            if (to is not null && !(q.Sort == "newest" && string.CompareOrdinal(to, p[dateField + ".lte"]) > 0)) p[dateField + ".lte"] = to;
        }
        if (q.MinRating is { } min)
        {
            p["vote_average.gte"] = min.ToString(CultureInfo.InvariantCulture);
            if (!p.ContainsKey("vote_count.gte")) p["vote_count.gte"] = "50"; // avoid titles rated by a handful of people
        }
        return p;
    }

    private static List<TitleSummary> Order(List<TitleSummary> items, BrowseQuery q) => q.Sort switch
    {
        "az" => items.OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase).ToList(),
        // Two-type discover results are merged, so interleave them by the requested order.
        "top" => items.OrderByDescending(i => i.VoteAverage ?? 0).ToList(),
        "newest" => items.OrderByDescending(i => i.ReleaseDate, StringComparer.Ordinal).ToList(),
        "oldest" => items.OrderBy(i => i.ReleaseDate ?? "9999", StringComparer.Ordinal).ToList(),
        "popular" when items.Select(i => i.MediaType).Distinct().Count() > 1 => items.OrderByDescending(i => i.VoteCount ?? 0).ToList(),
        _ => items,
    };

    internal static (string? From, string? To) DecadeRange(string y) => y switch
    {
        "2020s" => ("2020-01-01", null),
        "2010s" => ("2010-01-01", "2019-12-31"),
        "2000s" => ("2000-01-01", "2009-12-31"),
        "1990s" => ("1990-01-01", "1999-12-31"),
        "pre1990" => (null, "1989-12-31"),
        _ => (null, null),
    };

    internal static bool InDecade(int year, string y) => y switch
    {
        "2020s" => year >= 2020,
        "2010s" => year is >= 2010 and <= 2019,
        "2000s" => year is >= 2000 and <= 2009,
        "1990s" => year is >= 1990 and <= 1999,
        "pre1990" => year <= 1989,
        _ => true,
    };

    // ------------------------------------------------------------------ details
    public async Task<TitleDetails?> GetDetailsAsync(MediaType type, int id, CancellationToken ct)
    {
        var json = await _client.GetAsync($"{type.ToSlug()}/{id}", new Dictionary<string, string?> { ["append_to_response"] = "credits" }, DetailsTtl, ct);
        return json is { } root ? MapDetails(root, type) : null;
    }

    internal static TitleDetails MapDetails(JsonElement e, MediaType type)
    {
        var s = MapSummary(e, type);
        var genres = new List<string>();
        if (e.TryGetProperty("genres", out var g) && g.ValueKind == JsonValueKind.Array)
            foreach (var x in g.EnumerateArray())
                if (Int(x, "id") is { } gid) genres.Add(GenreMap.Name(type, gid) is "Other" ? Str(x, "name") ?? "Other" : GenreMap.Name(type, gid));

        var cast = new List<CastMember>();
        var directors = new List<string>();
        var creators = new List<string>();
        string? credit = null;
        if (e.TryGetProperty("credits", out var credits))
        {
            if (credits.TryGetProperty("cast", out var c) && c.ValueKind == JsonValueKind.Array)
                foreach (var m in c.EnumerateArray().Take(8))
                    if (Str(m, "name") is { } n) cast.Add(new CastMember(n, Str(m, "character")));
            if (type == MediaType.Movie && credits.TryGetProperty("crew", out var crew) && crew.ValueKind == JsonValueKind.Array)
            {
                var dirs = crew.EnumerateArray().Where(x => Str(x, "job") == "Director").Select(x => Str(x, "name")).Where(n => n is not null).Distinct().Take(3).ToList();
                directors.AddRange(dirs!);
                if (dirs.Count > 0) credit = "Directed by " + string.Join(", ", dirs);
            }
        }
        if (type == MediaType.Tv && e.TryGetProperty("created_by", out var cb) && cb.ValueKind == JsonValueKind.Array)
        {
            var names = cb.EnumerateArray().Select(x => Str(x, "name")).Where(n => n is not null).Take(3).ToList();
            creators.AddRange(names!);
            if (names.Count > 0) credit = "Created by " + string.Join(", ", names);
        }

        int? runtime = Int(e, "runtime");
        if (runtime is null && e.TryGetProperty("episode_run_time", out var er) && er.ValueKind == JsonValueKind.Array && er.GetArrayLength() > 0 && er[0].TryGetInt32(out var rt)) runtime = rt;

        return new TitleDetails
        {
            TmdbId = s.TmdbId, MediaType = type, Title = s.Title, Year = s.Year, ReleaseDate = s.ReleaseDate, PosterPath = s.PosterPath,
            Overview = s.Overview, VoteAverage = s.VoteAverage, VoteCount = s.VoteCount, GenreIds = s.GenreIds,
            Genres = genres.Count > 0 ? genres : s.Genres,
            Tagline = Str(e, "tagline") is { Length: > 0 } tl ? tl : null,
            BackdropPath = Str(e, "backdrop_path"),
            RuntimeMinutes = runtime is > 0 ? runtime : null,
            Seasons = Int(e, "number_of_seasons"), Episodes = Int(e, "number_of_episodes"),
            Status = Str(e, "status"), CreditLine = credit, Cast = cast, Source = CatalogSource.Tmdb,
            Directors = directors, Creators = creators,
            ProductionCompanies = Names(e, "production_companies"),
            Networks = type == MediaType.Tv ? Names(e, "networks") : Array.Empty<string>(),
            Budget = type == MediaType.Movie && Long(e, "budget") is > 0 and var b ? b : null,        // 0 means "unknown" on TMDB
            Revenue = type == MediaType.Movie && Long(e, "revenue") is > 0 and var r ? r : null,
        };
    }

    // ------------------------------------------------------------------ mapping helpers
    internal static IEnumerable<TitleSummary> ReadResults(JsonElement root, MediaType type)
    {
        if (root.TryGetProperty("results", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var e in arr.EnumerateArray()) yield return MapSummary(e, type);
    }

    internal static TitleSummary MapSummary(JsonElement e, MediaType type)
    {
        var date = Str(e, type == MediaType.Movie ? "release_date" : "first_air_date");
        int? year = date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), out var yy) ? yy : null;
        var ids = new List<int>();
        if (e.TryGetProperty("genre_ids", out var gi) && gi.ValueKind == JsonValueKind.Array)
            foreach (var x in gi.EnumerateArray()) if (x.TryGetInt32(out var v)) ids.Add(v);

        double? avg = e.TryGetProperty("vote_average", out var va) && va.ValueKind == JsonValueKind.Number ? Math.Round(va.GetDouble(), 1) : null;
        int? count = Int(e, "vote_count");
        return new TitleSummary
        {
            TmdbId = Int(e, "id") ?? 0,
            MediaType = type,
            Title = Str(e, type == MediaType.Movie ? "title" : "name") ?? "Untitled",
            Year = year,
            ReleaseDate = string.IsNullOrEmpty(date) ? null : date,
            PosterPath = Str(e, "poster_path"),
            Overview = Str(e, "overview"),
            VoteAverage = count is 0 ? null : avg,
            VoteCount = count,
            GenreIds = ids,
            Genres = ids.Select(i => GenreMap.Name(type, i)).Where(n => n != "Other").ToList(),
        };
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l) ? l : null;

    /// <summary>The "name" of each object in an array property (production companies, networks), distinct, at most five.</summary>
    private static List<string> Names(JsonElement e, string name) =>
        e.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array
            ? arr.EnumerateArray().Select(x => Str(x, "name")).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim()).Distinct().Take(5).ToList()
            : new List<string>();

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;
}
