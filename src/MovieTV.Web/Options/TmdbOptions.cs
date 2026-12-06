namespace MovieTV.Web.Options;

/// <summary>
/// TMDB settings (section "Tmdb"). The access token is a secret: set it with user-secrets or the
/// Tmdb__ReadAccessToken environment variable, never in a committed file or in browser code.
/// </summary>
public class TmdbOptions
{
    public const string SectionName = "Tmdb";

    public string BaseUrl { get; set; } = "https://api.themoviedb.org/3/";
    public string ImageBaseUrl { get; set; } = "https://image.tmdb.org/t/p/";
    public string? ReadAccessToken { get; set; }

    /// <summary>Retries for transient failures (timeouts, 429, 5xx). Between 1 and 5.</summary>
    public int MaxRetries { get; set; } = 2;
    public int RetryDelayMs { get; set; } = 400;

    public int ListCacheMinutes { get; set; } = 30;
    public int DetailsCacheHours { get; set; } = 24;

    /// <summary>True when a real-looking token is configured. Otherwise the app runs on sample data.</summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ReadAccessToken)
        && !ReadAccessToken.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase)
        && !ReadAccessToken.Contains("placeholder", StringComparison.OrdinalIgnoreCase);
}
