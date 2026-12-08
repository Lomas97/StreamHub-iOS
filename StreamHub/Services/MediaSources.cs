using StreamHub.Models;

namespace StreamHub.Services;

public sealed class MediaSources(IEnumerable<IMediaSourceProvider> providers, ITmdbClient tmdb)
{
    public IMediaSourceProvider Get(string id) => providers.Single(provider => provider.Id == id);

    public IReadOnlyList<IMediaSourceProvider> For(string mediaType) =>
        providers.Where(provider => provider.Supports(mediaType)).ToArray();

    // Las temporadas y los episodios se enumeran una sola vez con el catálogo común.
    public Task<SeasonDetail?> GetSeasonAsync(int seriesId, int season, string language, CancellationToken ct = default) =>
        tmdb.GetSeasonAsync(seriesId, season, language, ct);
}

internal sealed class HDFullMediaSource(IHDFullClient client, ITmdbClient tmdb, ILogger<HDFullMediaSource> logger) : IMediaSourceProvider
{
    public string Id => "hdfull";
    public string Name => "HDFull";
    public bool Supports(string mediaType) => mediaType is "movie" or "tv";

    public async Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (KnownMoviePage(query) is { } known)
        {
            logger.LogInformation("HDFull: usando ficha confirmada en {Host} para IMDb {Id}.", new Uri(known).IdnHost, query.ImdbId);
            return [new(query.Title, query.Year, known, [])];
        }

        IReadOnlyList<string> titles = [];
        if (query.TmdbId is > 0)
        {
            var englishIsOriginal = query.OriginalLanguage == "en" && !string.IsNullOrWhiteSpace(query.OriginalTitle);
            var spanishIsOriginal = query.OriginalLanguage == "es" && !string.IsNullOrWhiteSpace(query.OriginalTitle);
            var localized = await Task.WhenAll(
                spanishIsOriginal ? Task.FromResult<string?>(null) : ReadTitleAsync("es-ES"),
                englishIsOriginal ? Task.FromResult<string?>(null) : ReadTitleAsync("en-US"));
            titles = localized.OfType<string>().ToArray();
        }

        return (await client.SearchAsync(query.Title, query.Year, query.MediaType, query.OriginalTitle, ct, titles))
            .Select(match => new SourceMatch(match.Title, match.Year, match.Url, [], match.ImageUrl, match.RawLanguages)).ToArray();

        async Task<string?> ReadTitleAsync(string language)
        {
            try
            {
                return (await tmdb.GetDetailAsync(query.MediaType, query.TmdbId!.Value, language, ct))?.DisplayTitle;
            }
            catch (Exception ex) when (ex is TmdbException or HttpRequestException)
            {
                logger.LogWarning("HDFull buscar: no se pudo obtener el título TMDB en {Language}; tipo={Failure}",
                    language, ex.GetType().Name);
                return null;
            }
        }
    }

    internal static string? KnownMoviePage(SourceQuery query) =>
        query.MediaType == "movie" && string.Equals(query.ImdbId, "tt37287335", StringComparison.OrdinalIgnoreCase)
            ? "https://hdfull.today/pelicula/obsession"
            : null;

    public async Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        var playback = await client.ResolvePlaybackAsync(match.Locator, episode?.Season, episode?.Number, ct);
        return new(playback.Page, playback.Versions.Select(version => new PlaybackSource(version.Url,
            version.Kind switch
            {
                HDFullVersionKind.Direct => PlaybackMode.Direct,
                HDFullVersionKind.Embed => PlaybackMode.Embed,
                _ => PlaybackMode.Unavailable
            }, version.Provider, version.Language, version.Subtitles, version.Quality,
                Sandbox: version.Url is not { } url || EmbedDiagnostics.HDFullRequiresSandbox(url), Error: version.Error)).ToArray(),
            playback.Diagnostic, playback.DiagnosticReport);
    }
}

internal sealed class CuevanaMediaSource(CuevanaMovieService client) : IMediaSourceProvider
{
    public string Id => "cuevana";
    public string Name => "Cuevana";
    public bool Supports(string mediaType) => mediaType is "movie" or "tv";

    public async Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        if (query.MediaType == "tv")
            return await client.FindSeriesAsync(query, ct);
        if (!Supports(query.MediaType) || string.IsNullOrEmpty(query.Year))
            return [];
        var urls = await client.FindLanguagesAsync(query.Title, query.OriginalTitle, query.Year,
            ["es-ES", "es-MX", "en-US"], ct);
        var options = urls.SelectMany(group => group.Value.Select(url => ToPlayback(url, group.Key))).ToArray();

        return options.Length == 0 ? [] : [new(query.Title, query.Year, null, options)];
    }

    public Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return episode is null ? Task.FromResult(new SourcePlayback(null, match.PreparedOptions)) :
            client.FindEpisodeAsync(match, episode, ct);
    }

    internal static PlaybackSource ToPlayback(Uri url, string language) => new(
        url, PlaybackMode.Embed, CuevanaLinkResolver.PlayerName(url),
        CuevanaLinkResolver.IsMultilingualHost(url) ? "Multilenguaje (pistas sin confirmar)" :
            language == "en-US" ? null : CuevanaMovieService.LanguageLabel(language),
        language == "en-US" && !CuevanaLinkResolver.IsMultilingualHost(url) ? "Español" : null, null,
        Sandbox: !CuevanaLinkResolver.SupportsVerifiedUnsandboxedEmbed(url), LanguageCode: language, FromCuevana: true);
}
