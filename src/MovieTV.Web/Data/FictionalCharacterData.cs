using MovieTV.Web.Data.Entities;

namespace MovieTV.Web.Data;

/// <summary>
/// Six ORIGINAL FICTIONAL CHARACTERS, added for fun next to the original sample community (<see cref="SampleCommunityData"/>).
/// <para>
/// They are not based on, and do not refer to, any real person. Each has a made-up name, a made-up bio and one comic film-and-TV taste.
/// They are seeded exactly like every other sample member: flagged IsSample, no password, locked out, never able to sign in.
/// Everything is labelled: "(Fictional Character)" on the display name, "FICTIONAL CHARACTER" at the start of the bio,
/// "[Fictional Character]" at the start of every review, plus the "Sample" tag the UI already shows for sample members.
/// Reviews are written in an impersonal review voice (no "I", "my" or "we"), so nothing reads as a statement by a real person.
/// </para>
/// Uses the same eleven sample titles (TMDB ids as in SampleCatalog) and the same record types, so the existing seeder handles it.
/// </summary>
public static class FictionalCharacterData
{
    public const string DisplayLabel = "(Fictional Character)";
    public const string ReviewMarker = "[Fictional Character]";
    public const string BioMarker = "FICTIONAL CHARACTER, not based on any real person.";

    private const int Inception = 27205, Interstellar = 157336, Parasite = 496243, Shawshank = 278, Spirited = 129, InsideOut = 150540;
    private const int BreakingBad = 1396, Stranger = 66732, Lasso = 97546, BlackMirror = 42009;

    private static SampleCommunityData.Member C(string user, string name, string taste) =>
        new(user, $"{name} {DisplayLabel}", $"{BioMarker} Made up for fun. {taste}");

    public static readonly IReadOnlyList<SampleCommunityData.Member> Members = new[]
    {
        C("kettle_and_whiskers", "Bramwell Pickering", "Retired baker. Gentle, patient stories, kind coaches and cosy animation, always with a pot of tea and at least one cat nearby."),
        C("fanfare_fan", "Ottoline Brasswick", "Brass-band enthusiast. Epic space operas, big finales and anything that deserves a drum roll."),
        C("biggest_and_best", "Wendell Fairbanks", "Hands out superlatives. Fan of dramatic skylines, strong branding and stories where somebody wins."),
        C("crossword_and_calm", "Ignatius Flint", "Deadpan crossword addict. Prefers long-game plots, quiet escapes and as few hugs as possible."),
        C("curtain_call_club", "Perpetua Quillfeather", "Drama-school graduate with a flair for the theatrical. Art-house favourites, beautiful animation and a standing ovation for anything clever."),
        C("allotment_and_ensembles", "Rosalind Ashcombe", "Calm gardener and long-term planner. Ensemble stories, teamwork, gentle animation and slow, careful payoffs."),
    };

    private static SampleCommunityData.Entry M(string u, int id, string title, double stars, string? review = null) =>
        new(u, MediaType.Movie, id, title, stars, review is null ? null : $"{ReviewMarker} {review}");
    private static SampleCommunityData.Entry T(string u, int id, string title, double stars, string? review = null) =>
        new(u, MediaType.Tv, id, title, stars, review is null ? null : $"{ReviewMarker} {review}");

    // Four reviews each plus one rating-only title, so every character has a distinct, recognisable taste.
    // The wording is impersonal ("A coach who...", "Five stars"): no first person, no quotations.
    public static readonly IReadOnlyList<SampleCommunityData.Entry> Entries = new[]
    {
        // ---- kettle_and_whiskers: tea, cats, patience, kindness
        T("kettle_and_whiskers", Lasso, "Ted Lasso", 5, "A coach who solves every problem with kindness and biscuits. Add a tea break at half-time and this is perfection. Five stars, two sugar cubes."),
        M("kettle_and_whiskers", Shawshank, "The Shawshank Redemption", 4.5, "A very long wait with a very good ending. The best things arrive after a second pot of tea. Patience: rewarded."),
        M("kettle_and_whiskers", Spirited, "Spirited Away", 4.5, "A magical bathhouse where everybody is busy and nobody gets a proper tea break. A cat would have kept order in half the time. Still lovely."),
        M("kettle_and_whiskers", InsideOut, "Inside Out", 4, "Five feelings, one control room and no arguments about the tea. Joy makes a fine captain, though Sadness deserves a cat to cuddle."),
        T("kettle_and_whiskers", Stranger, "Stranger Things", 3.5),

        // ---- fanfare_fan: spectacle, brass bands
        M("fanfare_fan", Interstellar, "Interstellar", 5, "Enormous spaceship, enormous score, enormous emotions. The docking scene deserves a brass band of its own. Five stars, cymbals included."),
        M("fanfare_fan", Inception, "Inception", 4, "Dreams inside dreams inside dreams: a rehearsal schedule nobody could manage. The spinning top earns four stars for stamina."),
        M("fanfare_fan", Spirited, "Spirited Away", 4.5, "A grand bathhouse with excellent staffing and a very dramatic bath. Five stars if the dragon stopped being late for work. Four and a half for now."),
        M("fanfare_fan", InsideOut, "Inside Out", 4, "Excellent buttons. Every emotion gets a seat, a job and a colour, and the big finale hits all the right notes."),
        T("fanfare_fan", BlackMirror, "Black Mirror", 3),

        // ---- biggest_and_best: superlatives, skylines, branding, winners
        M("biggest_and_best", Inception, "Inception", 4.5, "Whole cities folding over themselves into the sky: the most spectacular skyline in cinema and quite possibly the best dream sequence ever filmed. Four and a half stars, the extra half for the architecture."),
        T("biggest_and_best", BreakingBad, "Breaking Bad", 4, "A very strong brand: instantly recognisable colours and a hat people remember. The business plan has serious risk problems, but the branding is outstanding. Four stars."),
        T("biggest_and_best", Lasso, "Ted Lasso", 4, "A coach so nice that it may be a record. Winning is also nice. Four stars, or five if the team won every single game."),
        M("biggest_and_best", Shawshank, "The Shawshank Redemption", 4.5, "Great ending, great escape, a lot of patience. Some call it too long. It is long, but it is the best kind of long."),
        T("biggest_and_best", Stranger, "Stranger Things", 3.5),

        // ---- crossword_and_calm: deadpan, long-game plots
        M("crossword_and_calm", Interstellar, "Interstellar", 4.5, "Patient planning across many years and no unnecessary speeches. The time dilation is the only part that counts as efficient. Four and a half stars, delivered with a nod."),
        M("crossword_and_calm", Inception, "Inception", 4, "Five moves ahead, nested inside five more. A well-organised plan with slightly too many explanations. Four stars and one raised eyebrow."),
        M("crossword_and_calm", Shawshank, "The Shawshank Redemption", 4, "Patience, a small rock hammer and nineteen years of calm. A schedule worth respecting. Four stars, deadpan."),
        T("crossword_and_calm", Lasso, "Ted Lasso", 3, "A great deal of smiling and a lot of hugging. Composure maintained throughout. Three stars, grudgingly warm."),
        T("crossword_and_calm", BreakingBad, "Breaking Bad", 3.5),

        // ---- curtain_call_club: theatre, art-house
        M("curtain_call_club", Parasite, "Parasite", 5, "A masterclass in tension and the best-staged staircase in modern cinema. Bravo! Five stars and a standing ovation."),
        M("curtain_call_club", Spirited, "Spirited Away", 4.5, "A masterpiece of hand-drawn animation, best enjoyed with a large box of chocolates. Only the lack of an interval keeps it from perfection."),
        M("curtain_call_club", Inception, "Inception", 4, "Stylish and complicated. Dreams within dreams within dreams: it plays like a very long dress rehearsal. Four stars, with a sigh."),
        T("curtain_call_club", Lasso, "Ted Lasso", 4, "Sport, but with feelings and a superb supporting cast. Splendid. Four stars and a deep theatrical bow."),
        T("curtain_call_club", BlackMirror, "Black Mirror", 4),

        // ---- allotment_and_ensembles: calm, gardens, teamwork
        M("allotment_and_ensembles", Interstellar, "Interstellar", 4.5, "A mission with a very long time horizon. Slow, careful planting pays off in the end. Four and a half stars, calmly."),
        M("allotment_and_ensembles", InsideOut, "Inside Out", 4, "Five emotions in harmony around one console: excellent teamwork. Sadness learns to contribute. A balanced film and a balanced four stars."),
        M("allotment_and_ensembles", Spirited, "Spirited Away", 4.5, "A quiet, masked guest who only wants company and a good meal. Gentle, strange and lovely. Four and a half stars, ideally with soup."),
        M("allotment_and_ensembles", Shawshank, "The Shawshank Redemption", 4, "A very patient plan carried out over decades, like a good vegetable patch. The long view wins. Four stars, plus a thoughtful pause among the beans."),
        T("allotment_and_ensembles", Lasso, "Ted Lasso", 4.5),
    };
}
