using StreamHub.Models;

namespace StreamHub.Services;

internal sealed class HDFullMediaSource(IHDFullClient client, ILogger<HDFullMediaSource> logger) : IMediaSourceProvider
{
    public string Id => "hdfull";
    public string Name => "HDFull";
    public bool SearchesByTitle => true;
    public bool Supports(string mediaType) => mediaType is "movie" or "tv";

    public async Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (KnownMoviePage(query) is { } known)
        {
            logger.LogInformation("HDFull: usando ficha confirmada en {Host} para IMDb {Id}.", new Uri(known).IdnHost, query.ImdbId);
            return [new(query.Title, query.Year, known, [])];
        }

        return (await client.SearchAsync(query.SpanishTitle ?? query.Title, query.Year, query.MediaType, query.OriginalTitle, ct, query.SearchTitles()))
            .Select(match => new SourceMatch(match.Title, match.Year, match.Url, [], match.ImageUrl, match.RawLanguages)).ToArray();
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
