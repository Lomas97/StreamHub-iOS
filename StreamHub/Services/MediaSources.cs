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
