namespace MovieTV.Web.Data.Entities;

/// <summary>Kind of TMDB record. Always stored together with the TMDB id.</summary>
public enum MediaType
{
    Movie = 0,
    Tv = 1,
}

public enum WatchStatus
{
    Planned = 0,
    Watching = 1,
    Watched = 2,
}
