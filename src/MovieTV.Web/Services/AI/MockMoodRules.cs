using System.Text.RegularExpressions;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// The keyword rules behind the MOCK mood interpretation. This is a transparent lookup table, not language understanding: a real
/// provider replaces it. Same spirit as the original prototype's lexicon, but it outputs catalog filters (genre names) instead of fictional tags.
/// </summary>
internal static class MockMoodRules
{
    private sealed record Rule(Regex Pattern, string? Mood, string? Direction, string[] Genres, bool AvoidWhenNegated = false);

    private static Regex R(string pattern) =>
        new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static readonly Rule[] Rules =
    {
        new(R(@"depress|hopeless|\bsad\b|\bcry\b|heartbroken|melanchol|grie[fv]"), "Sad / Melancholic", null, new[] { "Drama" }),
        new(R(@"\bhope(?!less)|uplift|inspir|happy ending|light at the end"), null, "Hopeful", new[] { "Drama" }),
        new(R(@"funny|laugh|comed|hilarious|goofy|silly|light-?hearted"), "Playful", null, new[] { "Comedy" }),
        new(R(@"cozy|cosy|comfort|feel-?good|wholesome|relax"), "Cozy / Relaxed", "Comforting", new[] { "Comedy", "Family", "Animation" }),
        new(R(@"scar(?:y|ed)|horror|spooky|creepy|terrif"), "Seeking a scare", null, new[] { "Horror" }, AvoidWhenNegated: true),
        new(R(@"romanc|love story|romantic|falling in love|heartbreak|break-?up"), "Romantic", null, new[] { "Romance" }),
        new(R(@"thrill|\btense\b|suspens|nail-?biting|gripping"), "Seeking tension", null, new[] { "Thriller", "Mystery" }),
        new(R(@"sci-?fi|science fiction|\bspace\b|futur|dystopi|time travel"), null, null, new[] { "Sci-Fi" }),
        new(R(@"\baction\b|adrenaline|explosi"), "Seeking excitement", null, new[] { "Action" }),
        new(R(@"mind-?bending|\btwist|puzzl|keeps? me thinking"), "Curious", "Mind-stimulating", new[] { "Mystery", "Sci-Fi", "Thriller" }),
        new(R(@"fantasy|magic|dragons?|wizard"), null, null, new[] { "Fantasy" }),
        new(R(@"animat|cartoon|anime"), null, null, new[] { "Animation" }),
        new(R(@"documentar"), null, null, new[] { "Documentary" }),
    };

    // "no / not / without / avoid / nothing" followed by a word: that word is negated ("nothing scary", "not too sad").
    private static readonly Regex Negation = R(@"\b(?:no|not|without|avoid|nothing|never)\s+(?:too\s+|very\s+|any\s+)?(\w+)");
    private static readonly Regex MovieWord = R(@"\b(?:movies?|films?)\b");
    private static readonly Regex TvWord = R(@"\b(?:tv|series|tv shows?)\b");

    public static MoodIntent Interpret(string text)
    {
        var negated = Negation.Matches(text).Select(m => (Start: m.Groups[1].Index, End: m.Groups[1].Index + m.Groups[1].Length)).ToList();
        bool IsNegated(Match m) => negated.Any(n => m.Index >= n.Start && m.Index < n.End);

        var moods = new List<string>();
        var genres = new List<string>();
        var avoid = new List<string>();
        string? direction = null;

        foreach (var rule in Rules)
        {
            var matches = rule.Pattern.Matches(text).ToList();
            if (matches.Count == 0) continue;

            if (matches.Any(m => !IsNegated(m)))
            {
                if (rule.Mood is not null && !moods.Contains(rule.Mood)) moods.Add(rule.Mood);
                direction ??= rule.Direction;
                foreach (var g in rule.Genres) if (!genres.Contains(g)) genres.Add(g);
            }
            else if (rule.AvoidWhenNegated)
            {
                foreach (var g in rule.Genres) if (!avoid.Contains(g)) avoid.Add(g);
            }
        }

        genres.RemoveAll(avoid.Contains);

        MediaType? type = null;
        var movie = MovieWord.IsMatch(text);
        var tv = TvWord.IsMatch(text);
        if (movie && !tv) type = MediaType.Movie;
        else if (tv && !movie) type = MediaType.Tv;

        return new MoodIntent(moods, direction, genres, avoid, type);
    }
}
