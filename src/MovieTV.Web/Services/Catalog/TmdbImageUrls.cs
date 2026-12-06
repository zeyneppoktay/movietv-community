using Microsoft.Extensions.Options;
using MovieTV.Web.Options;

namespace MovieTV.Web.Services.Catalog;

/// <summary>Builds image URLs on TMDB's image CDN (as required by the TMDB terms, images are not re-hosted).</summary>
public class TmdbImageUrls
{
    private readonly string _base;

    public TmdbImageUrls(IOptions<TmdbOptions> opt) => _base = opt.Value.ImageBaseUrl.TrimEnd('/') + "/";

    private string? Build(string size, string? path) =>
        string.IsNullOrEmpty(path) || !path.StartsWith('/') ? null : _base + size + path;

    public string? Poster(string? path) => Build("w342", path);
    public string? PosterLarge(string? path) => Build("w500", path);
    public string? Backdrop(string? path) => Build("w1280", path);
}
