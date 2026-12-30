using StreamHub.Models;

namespace StreamHub.Services;

internal sealed class HDFullMediaSource(IHDFullClient client, ILogger<HDFullMediaSource> logger, VidmolyResolver? vidmoly = null) : IMediaSourceProvider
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

        return (await client.SearchAsync(query.SpanishTitle ?? query.Title, query.Year, query.MediaType, query.OriginalTitle, ct, query.SearchTitles(), query.ImdbId))
            .Select(match => new SourceMatch(match.Title, match.Year, match.Url, [], match.ImageUrl, match.RawLanguages)).ToArray();
    }

    internal static string? KnownMoviePage(SourceQuery query) =>
        query.MediaType == "movie" && string.Equals(query.ImdbId, "tt37287335", StringComparison.OrdinalIgnoreCase)
            ? "https://hdfull.today/pelicula/obsession"
            : null;

    public async Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        var playback = await client.ResolvePlaybackAsync(match.Locator, episode?.Season, episode?.Number, ct);
        var options = playback.Versions.Select(version => new PlaybackSource(version.Url,
            version.Kind switch
            {
                HDFullVersionKind.Direct => PlaybackMode.Direct,
                HDFullVersionKind.Embed => PlaybackMode.Embed,
                _ => PlaybackMode.Unavailable
            }, version.Provider, version.Language, version.Subtitles, version.Quality,
                Sandbox: version.Url is not { } url || EmbedDiagnostics.HDFullRequiresSandbox(url), Error: version.Error)).ToArray();
        return new(playback.Page, await WithVidmolyAsync(options, ct), playback.Diagnostic, playback.DiagnosticReport);
    }

    // Vidmoly sale como HLS directo («Vidmoly directo») en lugar de su página, que en Windows bloquea SmartScreen
    // (vidmoly.biz marcado como malicioso); la página solo queda si el directo no se pudo sacar.
    private async Task<IReadOnlyList<PlaybackSource>> WithVidmolyAsync(IReadOnlyList<PlaybackSource> options, CancellationToken ct)
    {
        if (vidmoly is null) return options;
        var direct = await Task.WhenAll(options.Select(async option =>
            option.Mode == PlaybackMode.Embed && VidmolyResolver.Handles(option.Url) &&
            await vidmoly.ResolveAsync(option.Url!, ct) is { } stream
                ? option with { Url = stream, Mode = PlaybackMode.Direct, Provider = "Vidmoly directo", Sandbox = false, Format = StreamType.Hls }
                : null));
        return options.Zip(direct, (embed, stream) => stream is null ? new[] { embed } : new[] { stream })
            .SelectMany(pair => pair).ToArray();
    }
}
