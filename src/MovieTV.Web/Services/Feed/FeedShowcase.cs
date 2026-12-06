using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Models.Feed;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Web.Services.Feed;

/// <summary>
/// A small set of FICTIONAL demonstration activities shown in the Feed's demo area, in demo mode only. The usernames are invented and
/// refer to no real person: these are not accounts, not rows in the database and not anyone's real opinion. They
/// cannot be followed, liked, messaged or opened as a profile, never appear in a member's own feed, on title pages or in any average.
/// The texts are original, about the films and series only, and deliberately not written as quotations or in the first person.
/// </summary>
public static class FeedShowcase
{
    public const string Label = "Sample / Demo";
    private static readonly TimeSpan PosterBudget = TimeSpan.FromSeconds(3);
    public const string Disclaimer = "Fictional demo content. Not a real account, member or opinion.";

    private sealed record Entry(string Key, string Actor, string Type, MediaType Media, int TmdbId, string Title, double? Stars, string? Text, TimeSpan Ago);

    private const string Bruno = "balcony_bruno", Ivy = "intermission_ivy", Cass = "credits_cass";

    // Ids and titles are the ones in the built-in sample catalog.
    private static readonly Entry[] Entries =
    {
        new("showcase:1", Bruno, "rating", MediaType.Movie, 157336, "Interstellar", 4.5, null, TimeSpan.FromHours(3)),
        new("showcase:2", Ivy, "comment", MediaType.Tv, 97546, "Ted Lasso", null,
            "The locker-room scenes carry the season: small acts of patience that slowly change how the whole team talks to each other.", TimeSpan.FromHours(11)),
        new("showcase:3", Cass, "review", MediaType.Movie, 150540, "Inside Out", 5,
            "A bright, inventive adventure that treats sadness as something useful. The journey through long-term memory is a highlight.", TimeSpan.FromHours(28)),
        new("showcase:4", Ivy, "rating", MediaType.Movie, 129, "Spirited Away", 4.5, null, TimeSpan.FromHours(52)),
        new("showcase:5", Bruno, "review", MediaType.Movie, 27205, "Inception", 4,
            "The layered structure stays readable even at full speed, and the final scene is a neat argument starter for the walk home.", TimeSpan.FromHours(79)),
        new("showcase:6", Cass, "comment", MediaType.Tv, 66732, "Stranger Things", null,
            "The synth score and the bicycle chases set the mood early; the friendships are what keep the episodes moving.", TimeSpan.FromHours(122)),
        new("showcase:7", Bruno, "rating", MediaType.Tv, 1396, "Breaking Bad", 5, null, TimeSpan.FromHours(171)),
    };

    public const string CommunityLabel = "Sample / Demo";
    public const string CommunityDisclaimer = "Invented sample content. Not a real member or a real opinion.";
    public const int CommunityCount = 20;
    private static readonly TimeSpan CommunityPosterBudget = TimeSpan.FromSeconds(4);

    /// <summary>Recent invented activity by sample usernames (<see cref="ShowcaseTitleContent"/>), newest first. Nothing is stored.</summary>
    public static async Task<IReadOnlyList<ShowcaseActivity>> CommunityAsync(DateTimeOffset now, ICatalogService catalog, TmdbImageUrls? images, ILogger? log, CancellationToken ct)
    {
        var entries = ShowcaseTitleContent.Recent(now, CommunityCount);
        var result = new List<ShowcaseActivity>(entries.Count);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(CommunityPosterBudget);
        foreach (var e in entries)
        {
            var poster = await PosterAsync(e.Media, e.TmdbId, catalog, images, log, budget, ct);
            result.Add(new ShowcaseActivity("sample:" + e.Index, e.UserName, e.Type, e.Title, $"/title/{e.Media.ToSlug()}/{e.TmdbId}", e.Media.Label(),
                e.Stars, e.Text, e.WhenUtc(now), poster, CommunityLabel, CommunityDisclaimer));
        }
        return result;
    }

    private static async Task<string?> PosterAsync(MediaType media, int id, ICatalogService catalog, TmdbImageUrls? images, ILogger? log, CancellationTokenSource budget, CancellationToken ct)
    {
        if (budget.IsCancellationRequested) return null;   // out of time: this and later cards go without
        try { return images?.Poster((await catalog.GetDetailsAsync(media, id, budget.Token))?.PosterPath); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is not OperationCanceledException) { log?.LogWarning("Feed demo content: poster lookup failed ({Type}).", ex.GetType().Name); return null; }
    }

    /// <summary>Newest first, dated relative to <paramref name="now"/>, with a poster where the catalog has one.</summary>
    public static async Task<IReadOnlyList<ShowcaseActivity>> BuildAsync(DateTimeOffset now, ICatalogService catalog, TmdbImageUrls? images, ILogger? log, CancellationToken ct)
    {
        var result = new List<ShowcaseActivity>(Entries.Length);
        // Posters are a nicety: all lookups share one short budget, so a slow catalog never holds up the Feed.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(PosterBudget);
        foreach (var e in Entries.OrderBy(x => x.Ago))
        {
            var poster = await PosterAsync(e.Media, e.TmdbId, catalog, images, log, budget, ct);
            result.Add(new ShowcaseActivity(e.Key, e.Actor + " (fictional)", e.Type, e.Title, $"/title/{e.Media.ToSlug()}/{e.TmdbId}", e.Media.Label(),
                e.Stars, e.Text, now.UtcDateTime - e.Ago, poster, Label, Disclaimer));
        }
        return result;
    }
}
