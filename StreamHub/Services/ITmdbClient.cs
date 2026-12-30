using StreamHub.Models;

namespace StreamHub.Services;

public interface ITmdbClient
{
    Task<TmdbConfiguration> GetConfigurationAsync(CancellationToken ct = default);
    Task<TmdbPage<MediaSummary>> GetTrendingAsync(string mediaType, string language, CancellationToken ct = default);
    Task<TmdbPage<MediaSummary>> DiscoverAsync(string mediaType, string language, string region, IEnumerable<int>? providerIds = null, int? genreId = null, int page = 1, string? extraQuery = null, CancellationToken ct = default);
    Task<IReadOnlyList<Genre>> GetGenresAsync(string mediaType, string language, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Genre>>([]);
    Task<IReadOnlyList<WatchProvider>> GetCatalogPlatformsAsync(string mediaType, string language, string region, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<WatchProvider>>([]);
    Task<MediaSummary?> FindMovieByImdbAsync(string id, string language, CancellationToken ct = default) =>
        Task.FromResult<MediaSummary?>(null);
    Task<MediaDetail?> GetDetailAsync(string mediaType, int id, string language, CancellationToken ct = default);
    Task<SeasonDetail?> GetSeasonAsync(int tvId, int season, string language, CancellationToken ct = default);
    Task<RegionProviders?> GetWatchProvidersAsync(string mediaType, int id, string region, CancellationToken ct = default);
    Task<TmdbPage<MediaSummary>> SearchMultiAsync(string query, string language, int page = 1, CancellationToken ct = default);
    Task<IReadOnlyList<MediaSummary>> SuggestTitlesAsync(string query, string language, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<MediaSummary>>([]);
    Task<IReadOnlyList<Video>> GetVideosAsync(string mediaType, int id, string language, CancellationToken ct = default);
    Task<TmdbPage<MediaSummary>> GetListAsync(string path, string query = "", CancellationToken ct = default);
    Task<PersonDetail?> GetPersonAsync(int id, string language, CancellationToken ct = default) =>
        Task.FromResult<PersonDetail?>(null);
    Task<CollectionSummary?> GetCollectionAsync(int id, string language, CancellationToken ct = default) =>
        Task.FromResult<CollectionSummary?>(null);
    Task<string?> GetTitleLogoAsync(string mediaType, int id, string language, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);
    Task<IReadOnlyList<string>> GetAlternativeTitlesAsync(string mediaType, int id, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);
    /// <summary>Fondos del título (rutas de TMDb), para episodios sin fotograma.</summary>
    Task<IReadOnlyList<string>> GetBackdropPathsAsync(string mediaType, int id, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);
    Task<string> GetImageUrlAsync(string? path, string size = "w500", CancellationToken ct = default);
}
