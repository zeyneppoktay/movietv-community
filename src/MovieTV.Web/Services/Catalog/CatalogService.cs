using Microsoft.Extensions.Options;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.Catalog;
using MovieTV.Web.Options;

namespace MovieTV.Web.Services.Catalog;

/// <summary>
/// The catalog the rest of the app talks to. Uses TMDB when a token is configured and the labelled sample catalog
/// otherwise, so every feature keeps working without credentials. Controllers, views and the AI layer depend on this
/// interface only, never on TMDB or the sample data directly.
/// </summary>
public interface ICatalogService
{
    bool IsSampleMode { get; }
    Task<CatalogPage> BrowseAsync(BrowseQuery query, CancellationToken ct = default);

    /// <summary>Returns null when the title does not exist. Throws <see cref="TmdbUnavailableException"/> when TMDB is down.</summary>
    Task<TitleDetails?> GetDetailsAsync(MediaType type, int id, CancellationToken ct = default);
}

public class CatalogService : ICatalogService
{
    private readonly TmdbOptions _opt;
    private readonly TmdbCatalog _tmdb;
    private readonly SampleCatalog _sample;

    public CatalogService(IOptions<TmdbOptions> opt, TmdbCatalog tmdb, SampleCatalog sample)
    {
        _opt = opt.Value; _tmdb = tmdb; _sample = sample;
    }

    public bool IsSampleMode => !_opt.IsConfigured;

    public Task<CatalogPage> BrowseAsync(BrowseQuery query, CancellationToken ct = default) =>
        IsSampleMode ? Task.FromResult(_sample.Browse(query)) : _tmdb.BrowseAsync(query, ct);

    public Task<TitleDetails?> GetDetailsAsync(MediaType type, int id, CancellationToken ct = default) =>
        IsSampleMode ? Task.FromResult(_sample.GetDetails(type, id)) : _tmdb.GetDetailsAsync(type, id, ct);
}
