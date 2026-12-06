using Microsoft.EntityFrameworkCore;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.AI;
using MovieTV.Web.Services.Catalog;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// The signed-in member's favourite and avoided genres (stored in <see cref="UserPreferences"/>). The user id always comes from the
/// authentication cookie, so a member can only ever read or change their own preferences.
/// </summary>
public interface IGenrePreferences
{
    Task<GenrePreferencesDto> GetAsync(string userId, CancellationToken ct = default);

    /// <summary>Replaces both lists. Throws <see cref="AiRequestException"/> (a message safe to show) for an unknown genre, a genre in both lists or too many genres.</summary>
    Task<GenrePreferencesDto> SaveAsync(string userId, IReadOnlyList<string>? favorite, IReadOnlyList<string>? avoid, CancellationToken ct = default);
}

public sealed class GenrePreferences : IGenrePreferences
{
    /// <summary>At most this many genres per list: a list of everything says nothing.</summary>
    public const int MaxPerList = 8;

    private readonly AppDbContext _db;

    public GenrePreferences(AppDbContext db) => _db = db;

    public async Task<GenrePreferencesDto> GetAsync(string userId, CancellationToken ct = default)
    {
        var p = await _db.UserPreferences.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId, ct);
        return new GenrePreferencesDto(Parse(p?.FavoriteGenres), Parse(p?.AvoidGenres));
    }

    public async Task<GenrePreferencesDto> SaveAsync(string userId, IReadOnlyList<string>? favorite, IReadOnlyList<string>? avoid, CancellationToken ct = default)
    {
        var fav = Validate(favorite, "favourite");
        var avd = Validate(avoid, "avoided");
        var both = fav.FirstOrDefault(g => avd.Contains(g));
        if (both is not null) throw new AiRequestException($"“{both}” cannot be both a favourite genre and a genre to avoid.");

        var p = await _db.UserPreferences.FirstOrDefaultAsync(x => x.UserId == userId, ct);
        if (p is null) _db.UserPreferences.Add(p = new UserPreferences { UserId = userId });
        p.FavoriteGenres = string.Join(", ", fav);
        p.AvoidGenres = string.Join(", ", avd);
        await _db.SaveChangesAsync(ct);
        return new GenrePreferencesDto(fav, avd);
    }

    /// <summary>Saved comma-separated genre names in the catalog's spelling. Unknown names are ignored, nothing is guessed.</summary>
    public static IReadOnlyList<string> Parse(string? csv) =>
        (csv ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(n => GenreMap.UiGenres.FirstOrDefault(g => g.Equals(n, StringComparison.OrdinalIgnoreCase)))
            .Where(g => g is not null).Select(g => g!).Distinct().ToList();

    private static List<string> Validate(IReadOnlyList<string>? names, string kind)
    {
        var result = new List<string>();
        foreach (var n in names ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(n)) continue;
            var genre = GenreMap.UiGenres.FirstOrDefault(g => g.Equals(n.Trim(), StringComparison.OrdinalIgnoreCase))
                        ?? throw new AiRequestException($"Unknown genre “{(n.Trim().Length > 40 ? n.Trim()[..40] : n.Trim())}”.");
            if (!result.Contains(genre)) result.Add(genre);
        }
        if (result.Count > MaxPerList) throw new AiRequestException($"Choose at most {MaxPerList} {kind} genres.");
        return result;
    }
}
