namespace MovieTV.Web.Services.Matching;

/// <param name="SharedCount">Number of titles both members rated (n).</param>
/// <param name="Cosine">Cosine of the two rating vectors centred on 3 stars; null when either vector is all zero (no direction).</param>
/// <param name="Shrunk">Cosine multiplied by n / (n + 2); null exactly when <see cref="Cosine"/> is null.</param>
public readonly record struct TasteSimilarityResult(int SharedCount, double? Cosine, double? Shrunk);

/// <summary>
/// THE one taste-similarity formula, shared by the AI "For You" collaborative filter and the member matching page.
/// Similarity = cosine of both members' star ratings centred on 3 stars (the neutral point) over the titles BOTH rated, multiplied by the
/// shrinkage factor n / (n + 2). A 3-star rating has no direction, so a pair with no non-neutral overlap has no similarity.
/// Shrinkage caps small overlaps: even perfect agreement on n = 3 titles is only 3/5 = 60 %, on n = 4 it is 4/6 = 66.7 %, on n = 8 it is 80 %.
/// </summary>
public static class TasteSimilarity
{
    public const double Neutral = 3.0;

    public static TasteSimilarityResult Compute(IEnumerable<(double Mine, double Theirs)> shared)
    {
        double dot = 0, mineSq = 0, theirSq = 0; var n = 0;
        foreach (var (mine, theirs) in shared)
        {
            var x = mine - Neutral; var y = theirs - Neutral;
            dot += x * y; mineSq += x * x; theirSq += y * y; n++;
        }
        if (n == 0 || mineSq == 0 || theirSq == 0) return new TasteSimilarityResult(n, null, null);
        // Same expression, same order of operations as the original CollaborativeFilter so its results are bit-for-bit unchanged.
        var shrunk = dot / Math.Sqrt(mineSq * theirSq) * n / (n + 2.0);
        return new TasteSimilarityResult(n, dot / Math.Sqrt(mineSq * theirSq), shrunk);
    }

    /// <summary>Display percentage: round(100 * clamp(shrunk, 0, 1)); a negative similarity displays as 0 %.</summary>
    public static int ToPercent(double shrunk) => (int)Math.Round(100 * Math.Clamp(shrunk, 0.0, 1.0), MidpointRounding.AwayFromZero);
}
