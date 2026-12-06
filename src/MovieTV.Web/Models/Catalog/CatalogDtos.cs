namespace MovieTV.Web.Models.Catalog;

/// <summary>JSON shape of one title card returned to the browser.</summary>
public record TitleCardDto(
    int Id, string MediaType, string Title, int? Year, string? PosterUrl, string? Overview,
    IReadOnlyList<string> Genres, double? Rating, int? RatingCount, string Url, bool IsSample);

public record BrowseResponse(
    string Source, string? Notice, int Page, int TotalPages, int TotalResults, IReadOnlyList<TitleCardDto> Items);

public record ApiError(string Error);
