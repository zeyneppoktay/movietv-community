using MovieTV.Web.Models.Catalog;

namespace MovieTV.Web.Models.ViewModels;

public class BrowseViewModel
{
    public IReadOnlyList<string> Genres { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Years { get; init; } = Array.Empty<string>();
    public bool IsSampleMode { get; init; }
}

public class TitleDetailsViewModel
{
    public required TitleDetails Title { get; init; }
    public string? PosterUrl { get; init; }
    public string? BackdropUrl { get; init; }
    public Models.Community.CommunityRatingDto Community { get; init; } = new(null, 0, 0);
    public double? MyRating { get; init; }
}
