using System.Globalization;

namespace StreamHub.Services;

internal sealed class VidRiftSource : IMediaSourceProvider
{
    internal const string ProviderId = "vidrift";
    public string Id => ProviderId;
    public string Name => "7Movies · VidRift";
    public bool Supports(string mediaType) => mediaType is "movie" or "tv";

    public Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<SourceMatch> matches = Supports(query.MediaType) && query.TmdbId is > 0
            ? [new(query.Title, query.Year, FormattableString.Invariant($"{query.MediaType}/{query.TmdbId}"), [])]
            : [];
        return Task.FromResult(matches);
    }

    public Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var parts = match.Locator?.Split('/');
        if (parts is not { Length: 2 } ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id < 1)
            return Task.FromResult(new SourcePlayback(null, []));

        var path = (parts[0], episode) switch
        {
            ("movie", null) => FormattableString.Invariant($"movie/{id}"),
            ("tv", { Season: >= 0, Number: > 0 } tv) => FormattableString.Invariant($"tv/{id}/{tv.Season}/{tv.Number}"),
            _ => null
        };
        if (path is null)
            return Task.FromResult(new SourcePlayback(null, []));

        // El iframe oficial requiere su contexto normal para reproducir y exponer las pistas.
        var url = new Uri($"https://embed.vidrift.net/embed/{path}?fs=parent");
        return Task.FromResult(new SourcePlayback(null,
            [new(url, PlaybackMode.Embed, Name, null, null, null, Sandbox: false, SourceId: Id)]));
    }
}
