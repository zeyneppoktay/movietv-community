using System.Text.RegularExpressions;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Models.Catalog;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// The DEMO provider's comparison writer (part of <see cref="MockAIService"/>; not a language model). Everything it says is assembled by
/// fixed rules from the server-built facts (<see cref="ComparisonFactsBuilder"/>): shared genres, shared cast or companies, which title is
/// older or shorter, which has the higher TMDB score or community rating (only when the facts say that comparison is reliable). Each
/// insight cites the fact rows it uses. It never states a number that is not in the facts, never names a winner overall, and never
/// answers from knowledge it does not have: a question it cannot answer from the facts gets a plain "I can only answer from…".
/// </summary>
internal static class MockComparison
{
    private static readonly TimeSpan T = TimeSpan.FromMilliseconds(100);
    private const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Minutes = new(@"^(\d+) min", O, T);

    public static ComparisonResponse Build(ComparisonRequest request)
    {
        var titles = request.Titles;
        var facts = ComparisonFactsBuilder.Build(titles, request.Community);
        var ctx = new Ctx(titles, facts);
        // At most two similarities, then the differences and trade-offs: the cap would otherwise push the most informative facts out.
        var all = Insights(ctx).ToList();
        var insights = all.Where(i => i.Kind == "similarity").Take(2).Concat(all.Where(i => i.Kind != "similarity")).Take(AiLimits.MaxCompareInsights).ToList();
        var summary = Summary(ctx);
        var answer = request.CleanQuestion is { } q ? Answer(ctx, q) : null;
        var notice = ctx.Rows.Where(r => r.Key is "tmdb_score" or "community_rating" && r.Leader is null && !string.IsNullOrEmpty(r.Note) && r.Available is { } a && a.Any(x => x))
            .Select(r => r.Note!).FirstOrDefault();
        return new ComparisonResponse(MockAIService.Info, facts.Columns, facts.Rows, facts.SharedGenres, summary, insights, answer, notice);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    private sealed class Ctx
    {
        public Ctx(IReadOnlyList<TitleDetails> titles, ComparisonFacts facts) { Titles = titles; Facts = facts; Rows = facts.Rows; }
        public IReadOnlyList<TitleDetails> Titles { get; }
        public ComparisonFacts Facts { get; }
        public IReadOnlyList<ComparisonRow> Rows { get; }
        public int N => Titles.Count;
        public string Every => N == 2 ? "Both titles" : $"All {N} titles";
        public ComparisonRow? Row(string key) => Rows.FirstOrDefault(r => r.Key == key);
        public string Name(int i) => Titles[i].Title;
        public bool Has(ComparisonRow r, int i) => r.Available is { } a && a[i];
        public IEnumerable<int> With(ComparisonRow r) => Enumerable.Range(0, N).Where(i => Has(r, i));
        public string Value(ComparisonRow r, int i) => r.Values[i];
        public string Kind => Titles[0].MediaType == MediaType.Tv ? "TV series" : "films";
        public string Each(ComparisonRow r) => string.Join("; ", With(r).Select(i => $"{Name(i)}: {Value(r, i)}"));
        public string Year(ComparisonRow r, int i) => Value(r, i)[..Math.Min(4, Value(r, i).Length)];
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    private static IEnumerable<ComparisonInsight> Insights(Ctx c)
    {
        var list = new List<ComparisonInsight>();
        void Add(string kind, string text, params string[] basis) => list.Add(new ComparisonInsight(kind, text, basis));

        // ---- similarities (verified intersections) ----
        if (c.Facts.SharedGenres.Count > 0)
            Add("similarity", $"{c.Every} share the genre{(c.Facts.SharedGenres.Count == 1 ? "" : "s")} {string.Join(", ", c.Facts.SharedGenres)}.", "genres");
        if (c.Row("cast") is { SharedItems.Count: > 0 } cast)
            Add("similarity", $"{string.Join(", ", cast.SharedItems!.Take(3))} {(cast.SharedItems!.Count == 1 ? "appears" : "appear")} in the cast list of every title that has one.", "cast");
        if (c.Row("production") is { SharedItems.Count: > 0 } prod)
            Add("similarity", $"{string.Join(", ", prod.SharedItems!.Take(3))} {(prod.SharedItems!.Count == 1 ? "is" : "are")} among the production companies they have in common.", "production");
        if (c.Row("networks") is { SharedItems.Count: > 0 } net)
            Add("similarity", $"{string.Join(", ", net.SharedItems!.Take(3))} {(net.SharedItems!.Count == 1 ? "is" : "are")} among the networks they have in common.", "networks");
        if (c.Row("credits") is { Relation: "same" } credits && c.With(credits).Count() >= 2)
            Add("similarity", $"They share the same credit: {c.Value(credits, c.With(credits).First())}", "credits");

        // ---- differences ----
        if (c.Row("release") is { Relation: "differs" } rel && c.With(rel).Count() >= 2)
            Add("difference", "Release years: " + string.Join(", ", c.With(rel).Select(i => $"{c.Name(i)} ({c.Year(rel, i)})")) + ".", "release");

        if (c.Row("length") is { Relation: "differs" } len && c.With(len).Count() >= 2)
        {
            var mins = c.With(len).Select(i => (I: i, M: Minutes.Match(c.Value(len, i)))).Where(x => x.M.Success).Select(x => (x.I, Min: int.Parse(x.M.Groups[1].Value))).ToList();
            if (mins.Count == c.With(len).Count())
            {
                var shortest = mins.OrderBy(x => x.Min).First(); var longest = mins.OrderByDescending(x => x.Min).First();
                Add("tradeoff", $"{c.Name(shortest.I)} is the quickest watch at {c.Value(len, shortest.I)}; {c.Name(longest.I)} is the longest at {c.Value(len, longest.I)}.", "length");
            }
            else Add("difference", "Length: " + c.Each(len) + ".", "length");
        }

        foreach (var (key, label) in new[] { ("tmdb_score", "TMDB score"), ("community_rating", "community rating") })
            if (c.Row(key) is { Leader: { } lead } row)
                Add("difference", $"{c.Name(lead)} has the higher {label}. " + c.Each(row) + ".", key);

        if (c.Row("revenue") is { Leader: { } rl } revenue) Add("difference", $"{c.Name(rl)} has the higher reported revenue. " + c.Each(revenue) + ".", "revenue");
        if (c.Row("budget") is { Relation: "differs" } budget && c.With(budget).Count() >= 2) Add("difference", "Reported budgets: " + c.Each(budget) + ".", "budget");

        // ---- one trade-off across metrics: the higher-scored title is not the quickest watch ----
        if (c.Row("tmdb_score") is { Leader: { } sl } && c.Row("length") is { } l2 && c.Has(l2, sl))
        {
            var mins = c.With(l2).Select(i => (I: i, M: Minutes.Match(c.Value(l2, i)))).Where(x => x.M.Success).Select(x => (x.I, Min: int.Parse(x.M.Groups[1].Value))).ToList();
            if (mins.Count == c.N && mins.OrderBy(x => x.Min).First().I != sl)
            {
                var quick = mins.OrderBy(x => x.Min).First().I;
                Add("tradeoff", $"{c.Name(sl)} has the higher TMDB score but runs {c.Value(l2, sl)}; {c.Name(quick)} is the quicker watch at {c.Value(l2, quick)}.", "tmdb_score", "length");
            }
        }
        return list;
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    private static string Summary(Ctx c)
    {
        var parts = new List<string>
        {
            $"Compared {c.N} {c.Kind}: {string.Join(", ", Enumerable.Range(0, c.N).Select(c.Name))}.",
            c.Facts.SharedGenres.Count > 0 ? $"They share the genre{(c.Facts.SharedGenres.Count == 1 ? "" : "s")} {string.Join(", ", c.Facts.SharedGenres)}." : "They do not share a genre.",
        };
        if (c.Row("release") is { Relation: "differs" } rel && c.With(rel).Count() >= 2)
            parts.Add("Release years: " + string.Join(", ", c.With(rel).Select(i => $"{c.Name(i)} ({c.Year(rel, i)})")) + ".");
        if (c.Row("tmdb_score") is { Leader: { } lead }) parts.Add($"{c.Name(lead)} has the higher TMDB score.");
        else if (c.Row("tmdb_score") is { Relation: "unavailable" }) parts.Add("None of them has a TMDB score yet.");
        parts.Add("These are metric-by-metric facts, not a verdict on which title to prefer.");
        return string.Join(" ", parts);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The optional question: matched to topics by keywords (this is a rule-based demo), answered only from the facts.
    // ---------------------------------------------------------------------------------------------------------------------------
    private static readonly (string Topic, Regex Pattern)[] Topics =
    {
        ("verdict", new(@"\b(better|best|worse|worst|which (one )?(should|to)|should i (watch|pick|choose)|recommend|prefer|favou?rite|winner|worth)\b", O, T)),
        ("length", new(@"\b(long|longer|longest|short|shorter|shortest|runtime|length|minutes?|hours?|binge|quick|seasons?|episodes?)\b", O, T)),
        ("release", new(@"\b(new|newer|newest|old|older|oldest|recent|year|release[ds]?|when|date|came out)\b", O, T)),
        ("score", new(@"\b(rated|ratings?|scores?|popular|votes?|tmdb|highest|lowest)\b", O, T)),
        ("community", new(@"\b(community|members?|users?|site)\b", O, T)),
        ("genre", new(@"\b(genres?|kind of|type of|similar|alike|common|share|same)\b", O, T)),
        ("cast", new(@"\b(cast|actors?|actress(es)?|stars?|starring|appear)\b", O, T)),
        ("credits", new(@"\b(directors?|directed|creators?|created|made by|who made)\b", O, T)),
        ("production", new(@"\b(studios?|compan(y|ies)|produced|production|networks?|channel)\b", O, T)),
        ("money", new(@"\b(budget|cost|revenue|box office|earn(ed)?|gross(ed)?|money|profit)\b", O, T)),
        ("story", new(@"\b(about|plot|story|synopsis|themes?|mood|feel|vibe|scar(y|ier)|funn(y|ier)|sad(der)?|dark(er)?|romantic|exciting|emotional|violent|clever|twist)\b", O, T)),
    };

    private static string Answer(Ctx c, string question)
    {
        var topics = Topics.Where(t => t.Pattern.IsMatch(question)).Select(t => t.Topic).ToList();
        var sentences = new List<string>();

        string Compare(string key, string empty)
        {
            var r = c.Row(key);
            if (r is null || r.Available is null || !r.Available.Any(a => a)) return empty;
            var s = c.Each(r) + ".";
            if (r.Leader is { } l && r.LeaderLabel is { } label) s += $" {c.Name(l)} has the {char.ToLowerInvariant(label[0])}{label[1..]}.";
            else if (key is "tmdb_score" or "community_rating" && !string.IsNullOrEmpty(r.Note)) s += " " + r.Note;
            if (r.Available.Any(a => !a) && r.Available.Any(a => a)) s += $" {NotAvailableFor(c, r)}";
            return s;
        }

        foreach (var topic in topics.Where(t => t != "verdict"))
            sentences.Add(topic switch
            {
                "length" => "Length — " + Compare("length", "TMDB has no length for these titles.") + (c.Row("episode_length") is not null ? " Episode length — " + Compare("episode_length", "") : ""),
                "release" => "Release dates — " + Compare("release", "TMDB has no release dates for these titles."),
                "score" => "TMDB score — " + Compare("tmdb_score", "None of them has a TMDB score yet."),
                "community" => "Community rating — " + (c.Row("community_rating") is null ? "no community data was supplied." : Compare("community_rating", "No community ratings on this site yet.")),
                "genre" => c.Facts.SharedGenres.Count > 0 ? $"Shared genres: {string.Join(", ", c.Facts.SharedGenres)}. " + Compare("genres", "") : "They do not share a genre. " + Compare("genres", ""),
                "cast" => "Top cast — " + Compare("cast", "TMDB lists no cast for these titles."),
                "credits" => "Credits — " + Compare("credits", "TMDB lists no director or creator for these titles."),
                "production" => "Production — " + Compare(c.Row("networks") is not null ? "networks" : "production", "TMDB lists no production companies or networks for these titles."),
                "money" => c.Row("budget") is null && c.Row("revenue") is null ? "TMDB has no budget or revenue figures for these titles." : "Money — " + Compare("budget", "") + " " + Compare("revenue", ""),
                "story" => "I can't compare plots, moods or themes from this data. The table shows each TMDB synopsis as written.",
                _ => "",
            });

        if (topics.Contains("verdict"))
        {
            sentences.Insert(0, "I can't pick one title for you from this data: the facts support comparing specific things, not a verdict.");
            if (topics.Count == 1)
            {
                foreach (var key in new[] { "tmdb_score", "length", "release" })
                    if (c.Row(key) is { } r && r.Available is { } a && a.Any(x => x)) sentences.Add($"{r.Attribute} — {Compare(key, "")}");
            }
        }

        sentences = sentences.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => Regex.Replace(s.Trim(), @"\s+", " ")).ToList();
        if (sentences.Count == 0)
            return "I can only answer from the facts in the table: release dates, length, genres, TMDB score, community rating, cast, credits, production, budget and revenue. " +
                   "I can't judge things like mood or taste from this data.";
        return string.Join(" ", sentences);
    }

    private static string NotAvailableFor(Ctx c, ComparisonRow r) =>
        "Not available for " + string.Join(", ", Enumerable.Range(0, c.N).Where(i => !c.Has(r, i)).Select(c.Name)) + ".";
}
