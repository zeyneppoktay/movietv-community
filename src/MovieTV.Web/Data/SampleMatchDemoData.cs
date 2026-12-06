using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Data;

/// <summary>
/// FICTIONAL members and star ratings for demonstrating the Matches page in Development. Nothing here is a real person or a real opinion.
/// Every member is flagged IsSample, has no password and is locked out, and every display name and bio says "Sample".
/// The members rate a set of widely known titles (TMDB ids below) with different tastes, so a tester who rates a few of them sees
/// matches at different percentages. Ratings only: no reviews.
/// </summary>
public static class SampleMatchDemoData
{
    public const string DisplayLabel = "(Sample)";
    public const string BioMarker = "SAMPLE member for the Matches demo, made up and not a real person.";

    public record Member(string UserName, string DisplayName, string Bio);
    public record Rate(string UserName, MediaType Type, int TmdbId, double Stars);

    // TMDB ids. Tv: 456, 1396 Breaking Bad, 2316 The Office, 2710, 4057 Criminal Minds, 69740 Ozark. Movie: 771.
    private const int T456 = 456, BreakingBad = 1396, Office = 2316, T2710 = 2710, CriminalMinds = 4057, Ozark = 69740, M771 = 771;

    /// <summary>Real titles these made-up members rate, so their profiles can name them without a catalog call. Key: (media type, TMDB id).</summary>
    public static readonly IReadOnlyDictionary<(MediaType Type, int Id), string> Titles = new Dictionary<(MediaType, int), string>
    {
        [(MediaType.Tv, T456)] = "The Simpsons", [(MediaType.Movie, M771)] = "Home Alone", [(MediaType.Tv, BreakingBad)] = "Breaking Bad",
        [(MediaType.Tv, Office)] = "The Office", [(MediaType.Tv, T2710)] = "It's Always Sunny in Philadelphia",
        [(MediaType.Tv, CriminalMinds)] = "Criminal Minds", [(MediaType.Tv, Ozark)] = "Ozark",
    };

    private static Member S(string user, string name, string taste) => new(user, $"{name} {DisplayLabel}", $"{BioMarker} {taste}");

    public static readonly IReadOnlyList<Member> Members = new[]
    {
        S("match_demo_alder", "Alder Finch", "Likes crime dramas and sitcoms."),
        S("match_demo_brook", "Brook Tamsin", "Rates generously, mostly comedies."),
        S("match_demo_cedar", "Cedar Vance", "Hard to please. Dramas only."),
        S("match_demo_dune", "Dune Marlowe", "Sitcom fan with a soft spot for family films."),
        S("match_demo_ember", "Ember Quill", "Thrillers and crime series."),
        S("match_demo_fern", "Fern Okafor", "Watches a bit of everything."),
    };

    private static Rate T(string u, int id, double stars) => new(u, MediaType.Tv, id, stars);
    private static Rate M(string u, int id, double stars) => new(u, MediaType.Movie, id, stars);

    public static readonly IReadOnlyList<Rate> Ratings = new[]
    {
        T("match_demo_alder", BreakingBad, 4.5), T("match_demo_alder", Ozark, 4.5), T("match_demo_alder", CriminalMinds, 4.0), T("match_demo_alder", Office, 3.5), T("match_demo_alder", T456, 3.0),
        T("match_demo_brook", Office, 5.0), T("match_demo_brook", T456, 4.5), M("match_demo_brook", M771, 5.0), T("match_demo_brook", T2710, 4.5), T("match_demo_brook", BreakingBad, 3.5),
        T("match_demo_cedar", BreakingBad, 3.0), T("match_demo_cedar", Ozark, 2.5), T("match_demo_cedar", CriminalMinds, 2.0), T("match_demo_cedar", Office, 1.5), T("match_demo_cedar", T2710, 1.0),
        T("match_demo_dune", Office, 4.5), T("match_demo_dune", T456, 5.0), M("match_demo_dune", M771, 4.0), T("match_demo_dune", T2710, 5.0), T("match_demo_dune", CriminalMinds, 3.0), T("match_demo_dune", Ozark, 3.5),
        T("match_demo_ember", CriminalMinds, 5.0), T("match_demo_ember", Ozark, 4.0), T("match_demo_ember", BreakingBad, 4.0), T("match_demo_ember", T456, 2.0), M("match_demo_ember", M771, 2.5),
        T("match_demo_fern", BreakingBad, 3.5), T("match_demo_fern", Office, 4.0), T("match_demo_fern", T456, 4.0), T("match_demo_fern", Ozark, 3.0), M("match_demo_fern", M771, 4.5), T("match_demo_fern", T2710, 3.5),
    };
}
