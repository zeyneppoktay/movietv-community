namespace MovieTV.Web.Data.Entities;

public class UserPreferences
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;

    /// <summary>Comma-separated TMDB genre names the user likes.</summary>
    public string FavoriteGenres { get; set; } = string.Empty;

    /// <summary>Comma-separated genre names the user wants to avoid.</summary>
    public string AvoidGenres { get; set; } = string.Empty;
}
