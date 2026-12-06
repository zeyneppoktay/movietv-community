using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Data;

/// <summary>
/// FICTIONAL sample community content carried over from the original prototype (members, star ratings and review text), restricted to the
/// 11 sample titles. Nothing here is a real person or a real opinion; everything seeded from it is flagged IsSample and is
/// shown with a "Sample" label. The TMDB ids are the same ones SampleCatalog uses.
/// </summary>
public static class SampleCommunityData
{
    public record Member(string UserName, string DisplayName, string Bio);
    public record Entry(string UserName, MediaType Type, int TmdbId, string Title, double Stars, string? Review);

    // TMDB ids of the 11 sample titles (see SampleCatalog)
    private const int Inception = 27205, Interstellar = 157336, Parasite = 496243, Shawshank = 278, Spirited = 129, InsideOut = 150540;
    private const int BreakingBad = 1396, Stranger = 66732, Lasso = 97546, Chernobyl = 87108, BlackMirror = 42009;

    public static readonly IReadOnlyList<Member> Members = new Member[]
    {
        new("nora_cinema", "Nora Whitfield", "Quiet dramas, animation, and anything that makes me cry in a good way."),
        new("kayla_comfort", "Kayla Brooks", "Comfort watcher. If it has kindness and a happy ending, I'm in."),
        new("marcus_reels", "Marcus Bell", "Underdogs, redemption arcs, and big-hearted dramas."),
        new("dmitri_slowburn", "Dmitri Volkov", "Slow cinema, quiet sci-fi, and films that sit with you for days."),
        new("priya_binge", "Priya Nair", "TV first. I have strong opinions about season finales."),
        new("theo_anime", "Theo Nakamura", "Animation, fantasy, and anything with a beautiful score."),
        new("sofia_noir", "Sofia Reyes", "Thrillers, crime and psychological puzzles. The darker the better."),
        new("hannah_hollywood", "Hannah Cho", "Classic crowd-pleasers."),
        new("leo_firstreel", "Leo Anders", "Just joined. Still rating my first few titles!"),
    };

    private static Entry M(string u, int id, string title, double stars, string? review = null) => new(u, MediaType.Movie, id, title, stars, review);
    private static Entry T(string u, int id, string title, double stars, string? review = null) => new(u, MediaType.Tv, id, title, stars, review);

    public static readonly IReadOnlyList<Entry> Entries = new Entry[]
    {
        M("marcus_reels", Inception, "Inception", 4.5, "A smart blockbuster. The layered heist keeps you hooked until the final shot."),
        M("dmitri_slowburn", Inception, "Inception", 3.5, "Clever but a little cold. I admired it more than I felt it."),
        M("sofia_noir", Inception, "Inception", 4),

        M("marcus_reels", Interstellar, "Interstellar", 5, "Epic and emotional. The docking scene alone is worth the ticket."),
        M("sofia_noir", Interstellar, "Interstellar", 3.5, "Gorgeous, but the last act gets too sentimental for my taste."),
        M("nora_cinema", Interstellar, "Interstellar", 4),
        M("dmitri_slowburn", Interstellar, "Interstellar", 4),

        M("sofia_noir", Parasite, "Parasite", 5, "Dark, funny and perfectly constructed. The tonal shift is masterful."),
        M("dmitri_slowburn", Parasite, "Parasite", 4.5, "Class tension builds like a pressure cooker."),
        M("nora_cinema", Parasite, "Parasite", 4),

        M("marcus_reels", Shawshank, "The Shawshank Redemption", 5, "Hope is a good thing. A film about friendship and patience."),
        M("hannah_hollywood", Shawshank, "The Shawshank Redemption", 5, "The best prison movie ever made. I rewatch it every few years."),

        M("nora_cinema", Spirited, "Spirited Away", 5, "A dreamlike masterpiece. I rewatch it when I need courage."),
        M("theo_anime", Spirited, "Spirited Away", 5, "Studio Ghibli at its peak. The bathhouse is full of tiny details."),
        M("kayla_comfort", Spirited, "Spirited Away", 4),

        M("theo_anime", InsideOut, "Inside Out", 5, "Pixar at its most emotionally honest. The memory-dump sequences are pure imagination."),
        M("kayla_comfort", InsideOut, "Inside Out", 4.5, "Gentle and clever. I love that Sadness gets to save the day."),
        M("nora_cinema", InsideOut, "Inside Out", 4.5),
        M("marcus_reels", InsideOut, "Inside Out", 4),
        M("sofia_noir", InsideOut, "Inside Out", 3),
        M("leo_firstreel", InsideOut, "Inside Out", 5),

        T("sofia_noir", BreakingBad, "Breaking Bad", 5, "Perfect escalation from the first episode to the last."),
        T("priya_binge", BreakingBad, "Breaking Bad", 3.5, "Great, but too bleak for my comfort."),

        T("priya_binge", Stranger, "Stranger Things", 3.5, "Nostalgic fun, though later seasons felt stretched."),

        T("nora_cinema", Lasso, "Ted Lasso", 5, "Kindness as a coaching philosophy, and it's genuinely moving."),
        T("kayla_comfort", Lasso, "Ted Lasso", 5, "Comfort in every episode. I rewatch it constantly."),
        T("priya_binge", Lasso, "Ted Lasso", 5),
        T("marcus_reels", Lasso, "Ted Lasso", 4),
        T("theo_anime", Lasso, "Ted Lasso", 4),

        T("sofia_noir", Chernobyl, "Chernobyl", 5, "Chilling and meticulous. Nothing feels exaggerated."),

        T("sofia_noir", BlackMirror, "Black Mirror", 5, "Nothing else comes close for unsettling ideas."),
        T("priya_binge", BlackMirror, "Black Mirror", 3, "Hit and miss. The best episodes are brilliant, the rest are just bleak."),
    };

    /// <summary>Stable pseudo-random date in the 150 days before 2026-09-01, so seeded data is identical on every machine and every run.</summary>
    public static DateTime DateFor(string userName, int tmdbId, MediaType type)
    {
        uint h = 2166136261;
        foreach (var c in $"{userName}|{type}|{tmdbId}") { h ^= c; h *= 16777619; }
        var days = (int)(h % 150);
        var hours = (int)((h >> 8) % 24);
        return new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(-days).AddHours(hours);
    }
}
