namespace MovieTV.Web.Data.Entities;

/// <summary>Cached TMDB JSON response (catalog data only, never user data).</summary>
public class TmdbCacheEntry
{
    public int Id { get; set; }
    public string Key { get; set; } = string.Empty;
    public string Json { get; set; } = string.Empty;
    public DateTime ExpiresUtc { get; set; }
}
