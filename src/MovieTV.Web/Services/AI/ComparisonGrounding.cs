using System.Text.RegularExpressions;
using MovieTV.Web.Models.AI;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// The output rules for comparison text (summary, insights, answer), applied by <see cref="GuardedAIService"/> to every provider.
/// The facts are built on the server (<see cref="ComparisonFactsBuilder"/>); a provider may only explain them. Text is accepted only if
/// <list type="bullet">
/// <item>it is the right size, plain text (no markup, links or control characters);</item>
/// <item>every number in it appears in the facts it rests on (a made-up runtime, rating, year or vote count is rejected);</item>
/// <item>it quotes no title other than the selected ones, names no person, place or company that is not in the facts, and makes no claim
/// the facts do not contain (awards, critics, other rating sites, streaming services, adaptations);</item>
/// <item>it does not call a title "better", "best" or "worse": the data supports comparisons of specific metrics, never a verdict;</item>
/// <item>for an insight: it cites at least one fact row (by key) that exists and has data, and uses only numbers from the cited rows.</item>
/// </list>
/// Rejected insights are dropped; a rejected summary is replaced by the server's neutral summary; a rejected answer is dropped. In each
/// case a notice says so. A provider response that is structurally broken is not handled here: the caller raises
/// <see cref="AiInvalidResponseException"/>.
/// </summary>
internal static class ComparisonGrounding
{
    public sealed record Result(string Summary, IReadOnlyList<ComparisonInsight> Insights, string? Answer, string? Notice, int Removed);

    public static readonly string[] Kinds = { "similarity", "difference", "tradeoff" };
    private const int MaxBasis = 4;
    private const int MaxNotice = 300;

    private const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly TimeSpan T = TimeSpan.FromMilliseconds(150);

    /// <summary>Sources and claims the comparison data does not contain.</summary>
    private static readonly Regex Unsupported = new(
        @"\b(awards?|oscars?|academy awards?|emmys?|baftas?|golden globes?|nominat\w*|won|wins?|critics?|critical(ly)?|reviews?|reviewers?|" +
        @"rotten tomatoes|imdb|metacritic|letterboxd|streaming|netflix|hulu|disney\+?|prime video|hbo|apple tv|sequels?|prequels?|remakes?|spin-?offs?|based on|box office hit)\b", O, T);

    /// <summary>Verdicts. The data can say "higher TMDB score", never "better".</summary>
    private static readonly Regex Verdict = new(
        @"\b(better|worse|best|worst|superior|inferior|objectively|undoubtedly|definitely|masterpieces?|must[- ]watch|overrated|underrated|greatest|winners?|" +
        @"perfect|flawless|amazing|incredible|brilliant|terrible|awful|garbage|trash|boring|a classic|timeless|iconic)\b", O, T);

    /// <summary>
    /// A capitalised word in the middle of a sentence is a name (a place, a person, a festival, a company). After the names that ARE in the
    /// facts have been removed, any that remain are claims about something the data does not contain. Sentence starts and acronyms are not names.
    /// </summary>
    private static readonly Regex ProperNoun = new(@"(?<=[a-z0-9,;)] )[A-Z][a-z][\w'’-]*", RegexOptions.CultureInvariant, T);

    private static readonly Regex Markup = new(@"[<>]|https?:|www\.|[\u0000-\u0008\u000B\u000C\u000E-\u001F]", O, T);
    private static readonly Regex Quoted = new("[“\"]([^”\"]{1,120})[”\"]", O, T);
    private static readonly Regex Number = new(@"\d[\d,]*(?:\.\d+)?", O, T);

    /// <summary>A number followed by one of these is a measurement (minutes, votes, money, a score), not a plain count such as "both" or "all 3".</summary>
    private static readonly Regex UnitAfter = new(@"^\s*(min|minutes?|hours?|hrs?|votes?|ratings?|seasons?|episodes?|million|billion|%|/\s*\d)", O, T);

    public static Result Check(ComparisonResponse raw, ComparisonRequest request, ComparisonFacts facts)
    {
        var names = AllowedNames(request, facts);
        var allNumbers = NumbersOf(facts.Rows);
        var removed = 0;
        string? notice = null;

        // ---- summary: replaced, never shown if unverifiable ----
        var summary = raw.Summary.Trim();
        if (Problem(summary, AiLimits.MaxCompareSummaryLength, allNumbers, names, facts) is not null)
        {
            summary = ComparisonFactsBuilder.NeutralSummary(facts); removed++;
        }

        // ---- insights: each must stand on cited facts ----
        var insights = new List<ComparisonInsight>();
        var rows = facts.Rows.Where(r => !string.IsNullOrEmpty(r.Key)).GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var i in raw.Insights ?? Array.Empty<ComparisonInsight>())
        {
            if (insights.Count >= AiLimits.MaxCompareInsights) { removed++; continue; }
            var basis = (i?.Basis ?? Array.Empty<string>()).Where(b => !string.IsNullOrWhiteSpace(b)).Select(b => b.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var ok = i is not null
                     && !string.IsNullOrWhiteSpace(i.Kind) && !string.IsNullOrWhiteSpace(i.Text)   // a null field from a malformed provider response drops the insight, never crashes
                     && Kinds.Contains(i.Kind, StringComparer.OrdinalIgnoreCase)
                     && basis.Count is >= 1 and <= MaxBasis
                     && basis.All(b => rows.TryGetValue(b, out var row) && row.Available is { } av && av.Any(a => a))
                     && !insights.Any(x => x.Text.Equals(i.Text.Trim(), StringComparison.OrdinalIgnoreCase));
            if (ok)
            {
                var allowed = NumbersOf(basis.Select(b => rows[b]));
                ok = Problem(i!.Text, AiLimits.MaxCompareInsightLength, allowed, names, facts) is null;
            }
            if (!ok) { removed++; continue; }
            insights.Add(new ComparisonInsight(i!.Kind.ToLowerInvariant(), i.Text.Trim(), basis.Select(b => rows[b].Key).ToList()));
        }

        // ---- answer: only when a question was asked, and only if it checks out ----
        string? answer = null;
        if (request.CleanQuestion is not null && !string.IsNullOrWhiteSpace(raw.Answer))
        {
            if (Problem(raw.Answer.Trim(), AiLimits.MaxCompareAnswerLength, allNumbers, names, facts) is null) answer = raw.Answer.Trim();
            else removed++;
        }

        // ---- the provider's own notice (for example "not enough information") passes the same checks ----
        if (!string.IsNullOrWhiteSpace(raw.Notice))
        {
            if (Problem(raw.Notice.Trim(), MaxNotice, allNumbers, names, facts) is null) notice = raw.Notice.Trim();
            else removed++;
        }
        if (removed > 0)
        {
            const string removedNotice = "Some AI text was removed because it contained statements that could not be checked against the TMDB data.";
            notice = notice is null ? removedNotice : notice + " " + removedNotice;
        }
        return new Result(summary, insights, answer, notice, removed);
    }

    /// <summary>Why the text is not acceptable, or null when it is.</summary>
    public static string? Problem(string? text, int max, ISet<string> allowedNumbers, ISet<string> allowedNames, ComparisonFacts facts)
    {
        if (string.IsNullOrWhiteSpace(text)) return "empty";
        var t = text.Trim();
        if (t.Length > max) return "too long";
        if (Markup.IsMatch(t)) return "markup or link";

        // Names that are facts (titles, people, companies, genres) are removed first: "Disney" or "2012" inside a real title is not a claim.
        var scrubbed = t;
        foreach (var n in allowedNames.OrderByDescending(n => n.Length)) scrubbed = scrubbed.Replace(n, " ", StringComparison.OrdinalIgnoreCase);

        if (Unsupported.IsMatch(scrubbed)) return "unsupported claim";
        if (Verdict.IsMatch(scrubbed)) return "verdict";
        if (ProperNoun.IsMatch(scrubbed)) return "name that is not in the facts";

        foreach (Match m in Quoted.Matches(t))
            if (!allowedNames.Contains(m.Groups[1].Value.Trim())) return "quoted title that was not selected";

        foreach (Match m in Number.Matches(scrubbed))
        {
            var n = Normalise(m.Value);
            if (allowedNumbers.Contains(n)) continue;
            // Only a plain count (1, 2 or 3: "both titles", "all 3") may go without being in the facts. A measurement may not:
            // "2 billion", "3 seasons" and "$2" must match the data exactly.
            var after = scrubbed[(m.Index + m.Length)..];
            var money = m.Index > 0 && scrubbed[m.Index - 1] == '$';
            if (n is "1" or "2" or "3" && !money && !UnitAfter.IsMatch(after)) continue;
            return "number that is not in the facts";
        }
        return null;
    }

    /// <summary>Every number that appears in the given rows' values (dates, minutes, scores, vote counts, money) and the published comparison thresholds.</summary>
    public static HashSet<string> NumbersOf(IEnumerable<ComparisonRow> rows)
    {
        var set = new HashSet<string> { AiLimits.MinVotesForComparison.ToString(), AiLimits.MinCommunityRatings.ToString() };   // the published thresholds
        foreach (var row in rows)
            foreach (var v in row.Values)
                foreach (Match m in Number.Matches(v)) set.Add(Normalise(m.Value));
        return set;
    }

    /// <summary>"1,234" and "01" and "1234" are the same number.</summary>
    private static string Normalise(string number)
    {
        var s = number.Replace(",", "");
        return decimal.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)
            ? d.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture) : s;
    }

    private static HashSet<string> AllowedNames(ComparisonRequest request, ComparisonFacts facts)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? s) { if (!string.IsNullOrWhiteSpace(s)) set.Add(s.Trim()); }
        foreach (var t in request.Titles)
        {
            Add(t.Title);
            // The credit line ("Directed by A, B" / "Created by C") is a fact too, and the only source of names in sample mode.
            if (!string.IsNullOrWhiteSpace(t.CreditLine))
                foreach (var n in Regex.Replace(t.CreditLine, "^(Directed|Created) by ", "", RegexOptions.CultureInvariant, T).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) Add(n);
            foreach (var c in t.Cast) Add(c.Name);
            foreach (var d in t.Directors) Add(d);
            foreach (var d in t.Creators) Add(d);
            foreach (var d in t.ProductionCompanies) Add(d);
            foreach (var d in t.Networks) Add(d);
            foreach (var g in t.Genres) Add(g);
        }
        foreach (var g in facts.SharedGenres) Add(g);
        return set;
    }
}
