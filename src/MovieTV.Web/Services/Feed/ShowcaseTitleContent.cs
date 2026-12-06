using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Community;

namespace MovieTV.Web.Services.Feed;

/// <summary>
/// FICTIONAL sample ratings, reviews and activity for well-known titles, part of the same code-only demonstration content as
/// <see cref="FeedShowcase"/>. The usernames are invented and have no account behind them. Nothing here is ever written to the database,
/// so it cannot reach a community average, a match score, a recommendation, a follow, a message or anyone's real activity. It appears in
/// demo mode only, always labelled. The titles that already have seeded sample reviews (<c>SampleCommunityData</c>) are not repeated.
/// Every TMDB id below was read back from the catalog with its title on 2026-12-05.
/// </summary>
public static class ShowcaseTitleContent
{
    /// <summary>One invented activity. <see cref="Stars"/> null: no rating. <see cref="Text"/> null: a rating without words.</summary>
    public sealed record Entry(int Index, MediaType Media, int TmdbId, string Title, string UserName, double? Stars, string? Text, bool Discovery, int DaysAgo, int Hour)
    {
        public string Type => Discovery ? "discovery" : Text is null ? "rating" : Stars is null ? "comment" : "review";
        /// <summary>Counted back from the start of today, so it is always in the past and does not change between page loads.</summary>
        public DateTime WhenUtc(DateTimeOffset now) => now.UtcDateTime.Date.AddDays(-DaysAgo).AddHours(-Hour);
    }

    private sealed record Raw(string User, double? Stars, string? Text, bool Discovery = false);
    private sealed record TitleSet(MediaType Media, int Id, string Title, Raw[] Entries);

    private static Raw R(string user, double stars, string? text = null) => new(user, stars, text);
    private static Raw Note(string user, string text) => new(user, null, text);
    private static Raw Found(string user, string text) => new(user, null, text, true);
    private static TitleSet Film(int id, string title, params Raw[] e) => new(MediaType.Movie, id, title, e);
    private static TitleSet Show(int id, string title, params Raw[] e) => new(MediaType.Tv, id, title, e);

    private static readonly TitleSet[] Titles =
    {
        Film(771, "Home Alone",
            R("popcorn_pilgrim", 4.5, "Still lands every holiday. The booby traps are cartoon logic at its best, but the quiet church scene is what I remember."),
            R("latenight_lena", 3.5, "Funny, though the last twenty minutes are rougher than I remembered."),
            R("matinee_mo", 5)),
        Show(1416, "Grey's Anatomy",
            R("bingewatch_bea", 4, "The early seasons move like a freight train. I came for the surgery and stayed for the friendships."),
            R("quiet_quentin", 2.5, "Too many disasters for one hospital. I tapped out somewhere in the middle."),
            Note("remote_control_ravi", "Starting a rewatch. Tissues are already on the table.")),
        Film(238, "The Godfather",
            R("reel_rosalie", 5, "Patient, shadowy and completely absorbing. Every family dinner feels like a negotiation, and the ending closes like a door."),
            R("subtitle_sam", 4.5, "Longer than I expected and I wouldn't cut a minute."),
            R("matinee_mo", 4)),
        Show(2316, "The Office",
            R("deskplant_dana", 5, "Awkward in the best possible way. The cold opens alone are worth it."),
            R("quiet_quentin", 3, "I laughed, but I watched half of it through my fingers."),
            R("popcorn_pilgrim", 4.5)),
        Film(155, "The Dark Knight",
            R("framebyframe_finn", 5, "A crime thriller wearing a cape. The interrogation scene still tightens my shoulders."),
            R("latenight_lena", 4, "Brilliant villain, slightly crowded final act."),
            Found("bingewatch_bea", "Finally added this to the weekend list after years of being told to.")),
        Show(1438, "The Wire",
            R("subtitle_sam", 5, "Slow to open up, then you realise every small character matters. It treats a whole city as the main character."),
            R("remote_control_ravi", 4, "Demands attention. Put the phone away."),
            R("reel_rosalie", 5)),
        Film(603, "The Matrix",
            R("neon_nadia", 4.5, "The lobby fight and the questions about what's real have both aged better than the phones."),
            R("matinee_mo", 4),
            Note("framebyframe_finn", "That green tint does so much work. Watch how it disappears outside the simulation.")),
        Show(136315, "The Bear",
            R("deskplant_dana", 4.5, "Loud, stressful and unexpectedly tender. The kitchen noise made me tense up on my own sofa."),
            R("quiet_quentin", 3, "Great acting, but I needed a lie-down after most episodes."),
            Found("popcorn_pilgrim", "Found this through a friend's recommendation. One episode in and already hungry.")),
        Film(13, "Forrest Gump",
            R("latenight_lena", 3, "Warm and well made, but it smooths over a lot of history to keep things sweet."),
            R("popcorn_pilgrim", 5, "I know it's sentimental. It gets me anyway."),
            R("reel_rosalie", 4)),
        Show(95480, "Slow Horses",
            R("remote_control_ravi", 4.5, "A spy thriller where everyone is a bit of a mess. Sharp, dry and very easy to keep watching."),
            R("neon_nadia", 4),
            Note("subtitle_sam", "The insults alone justify the next episode.")),
        Film(680, "Pulp Fiction",
            R("framebyframe_finn", 4.5, "The shuffled timeline is the fun: small talk that turns dangerous without warning."),
            R("quiet_quentin", 2.5, "I can see why people love it. The violence kept pushing me away."),
            R("neon_nadia", 5)),
        Show(1421, "Modern Family",
            R("matinee_mo", 4, "Comfortable, quick jokes and a family that actually likes each other."),
            R("deskplant_dana", 3.5),
            Found("latenight_lena", "Picked this up as background viewing and ended up paying attention.")),
        Film(120, "The Lord of the Rings: The Fellowship of the Ring",
            R("neon_nadia", 5, "The Shire feels like somewhere you could live, which is why leaving it hurts. The mines are a perfect set piece."),
            R("subtitle_sam", 4.5),
            R("bingewatch_bea", 4, "A long walk with excellent company.")),
        Show(57243, "Doctor Who",
            R("bingewatch_bea", 4.5, "Silly one week, properly frightening the next. That range is the whole charm."),
            R("latenight_lena", 3.5, "Uneven, but the good episodes are very good."),
            Note("popcorn_pilgrim", "Behind-the-sofa episodes are the best episodes.")),
        Film(862, "Toy Story",
            R("popcorn_pilgrim", 5, "Tight, funny and generous. Jealousy has rarely been explained so kindly."),
            R("deskplant_dana", 4.5),
            R("quiet_quentin", 4, "The early animation shows its age; the writing doesn't.")),
        Show(69740, "Ozark",
            R("quiet_quentin", 3.5, "Gripping, though the blue-grey gloom gets heavy after a few in a row."),
            R("remote_control_ravi", 4),
            R("reel_rosalie", 4.5, "Every fix creates two new problems, and I kept falling for it.")),
        Film(105, "Back to the Future",
            R("matinee_mo", 5, "Not a wasted scene. Every setup pays off, and the clock tower still works."),
            R("neon_nadia", 4.5),
            Found("framebyframe_finn", "Rewatching to take notes on how neatly the first act plants everything.")),
        Show(1420, "New Girl",
            R("deskplant_dana", 4, "The flatmate chemistry carries it. The made-up game episodes are a joy."),
            R("subtitle_sam", 3)),
        Film(550, "Fight Club",
            R("framebyframe_finn", 4, "Stylish and abrasive. Worth arguing about afterwards."),
            R("reel_rosalie", 2.5, "The craft is obvious; I just didn't enjoy the company."),
            R("neon_nadia", 4.5)),
        Show(4057, "Criminal Minds",
            R("remote_control_ravi", 3.5, "A reliable case-of-the-week machine. Best when it slows down for the team."),
            R("latenight_lena", 3)),
        Show(688, "The West Wing",
            R("reel_rosalie", 4.5, "Fast, hopeful and very talkative. The walking conversations are oddly thrilling."),
            R("quiet_quentin", 4)),
        Show(1413, "American Horror Story",
            R("neon_nadia", 3.5, "Each season is a gamble. When the style and the story agree, it's great."),
            R("latenight_lena", 2.5, "Big opening episodes, messy landings.")),
        Show(18165, "The Vampire Diaries",
            R("bingewatch_bea", 4, "Pure momentum. I kept saying one more episode and meaning none of it."),
            R("matinee_mo", 3)),
        Show(2691, "Two and a Half Men",
            R("matinee_mo", 3, "Some sharp one-liners, a lot of repeats of the same joke.")),
        Show(2710, "It's Always Sunny in Philadelphia",
            R("subtitle_sam", 4.5, "Terrible people, superb timing."),
            R("quiet_quentin", 2.5)),
        Show(79744, "The Rookie",
            R("popcorn_pilgrim", 3.5, "Easy, brisk police drama with a likeable lead."),
            R("remote_control_ravi", 3)),
        Show(84773, "The Lord of the Rings: The Rings of Power",
            R("neon_nadia", 3.5, "Gorgeous to look at. The pace asks for patience."),
            R("reel_rosalie", 3)),
    };

    /// <summary>All entries, with dates spread deterministically over about seven weeks.</summary>
    public static IReadOnlyList<Entry> All { get; } = Titles
        .SelectMany((t, ti) => t.Entries.Select((e, ei) => (t, e, n: ti * 3 + ei)))
        .Select(x => new Entry(x.n, x.t.Media, x.t.Id, x.t.Title, x.e.User, x.e.Stars, x.e.Text, x.e.Discovery, (x.n * 17) % 47, (x.n * 7) % 23))
        .ToList();

    /// <summary>The sample block of one title page, or null when this title has none. Its average is of the invented ratings only.</summary>
    public static TitleSamplesDto? ForTitle(MediaType media, int tmdbId, DateTimeOffset now)
    {
        var entries = All.Where(e => e.Media == media && e.TmdbId == tmdbId && !e.Discovery).OrderByDescending(e => e.WhenUtc(now)).ToList();
        if (entries.Count == 0) return null;
        var stars = entries.Where(e => e.Stars is not null).Select(e => e.Stars!.Value).ToList();
        return new TitleSamplesDto(stars.Count > 0 ? Math.Round(stars.Average(), 1) : null, stars.Count,
            entries.Select(e => new SampleReviewDto(e.UserName, e.Stars, e.Text, e.WhenUtc(now))).ToList());
    }

    /// <summary>The newest entries for the Feed, never two in a row about the same title where another is available.</summary>
    public static IReadOnlyList<Entry> Recent(DateTimeOffset now, int count)
    {
        var newest = All.OrderByDescending(e => e.WhenUtc(now)).ThenBy(e => e.Index).ToList();
        var picked = new List<Entry>();
        // At most one entry per title, so the Feed shows many different titles, plus every kind of activity.
        foreach (var e in newest)
            if (picked.Count < count && picked.All(p => (p.Media, p.TmdbId) != (e.Media, e.TmdbId))) picked.Add(e);
        foreach (var kind in new[] { "review", "rating", "comment", "discovery" })
            if (picked.All(p => p.Type != kind) && newest.FirstOrDefault(e => e.Type == kind) is { } extra) picked.Add(extra);
        return picked.OrderByDescending(e => e.WhenUtc(now)).ThenBy(e => e.Index).ToList();
    }
}
