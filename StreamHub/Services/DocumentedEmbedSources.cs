using System.Globalization;

namespace StreamHub.Services;

internal abstract class DocumentedEmbedSource(string id, string name, bool hasDocumentedEmbed = true,
    bool enabledByDefault = true, RemoteConfiguration? remote = null, PlaybackMode mode = PlaybackMode.Embed) : IMediaSourceProvider
{
    public string Id => id;
    public string Name => name;
    public bool EnabledByDefault => enabledByDefault;
    public bool Supports(string mediaType) => mediaType is "movie" or "tv";
    internal Uri DiagnosticBase => remote?.EmbedBaseFor(Id) ??
        new Uri(EmbedUrl(1, null).GetLeftPart(UriPartial.Authority));

    public Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<SourceMatch> matches = Supports(query.MediaType) && query.TmdbId is > 0
            ? [new(query.Title, query.Year, FormattableString.Invariant($"{query.MediaType}/{query.TmdbId}"), [])]
            : [];
        return Task.FromResult(matches);
    }

    public async Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        var playback = Playback(match, episode, ct);
        // Si el servidor dice que le falta el vídeo (los que publican esa consulta), sigue en el selector como «No disponible».
        if (playback.Options.Count > 0 && match.Locator?.Split('/') is [var kind, var number] &&
            int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var tmdbId) &&
            await EmbedAvailability.MissingAsync(Id, kind, tmdbId, episode, ct))
            return playback with { Options = [.. playback.Options.Select(option => option with { Error = EmbedAvailability.Unavailable })] };
        return playback;
    }

    private SourcePlayback Playback(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var parts = match.Locator?.Split('/');
        if (parts is not { Length: 2 } ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id < 1 ||
            parts[0] == "movie" && episode is not null ||
            parts[0] == "tv" && episode is not { Season: >= 0, Number: > 0 } ||
            !Supports(parts[0]))
            return new SourcePlayback(null, []);

        var local = EmbedUrl(id, episode);
        var url = remote?.EmbedBaseFor(Id) is { } endpoint
            ? new Uri(endpoint, local.PathAndQuery.TrimStart('/')) : local;
        return new SourcePlayback(mode == PlaybackMode.DesktopPage ? url : null,
            [new(url, mode, Name, null, null, null, SourceId: Id, HasDocumentedEmbed: hasDocumentedEmbed)]);
    }

    protected abstract Uri EmbedUrl(int id, SourceEpisode? episode);
}

internal sealed class ChillflixSource(RemoteConfiguration? remote = null)
    : DocumentedEmbedSource("chillflix", "Chillflix", enabledByDefault: false, remote: remote)
{
    protected override Uri EmbedUrl(int id, SourceEpisode? episode) =>
        DocumentedPlayerRoutes.Chillflix.Address(id, episode?.Season, episode?.Number);
}

internal sealed class VidLinkEmbedSource(bool enabledByDefault = false, RemoteConfiguration? remote = null)
    : DocumentedEmbedSource("vidlink", "VidLink", enabledByDefault: enabledByDefault, remote: remote)
{
    protected override Uri EmbedUrl(int id, SourceEpisode? episode) =>
        DocumentedPlayerRoutes.VidLink.Address(id, episode?.Season, episode?.Number);
}

internal sealed class DirectoryEmbedSource(DirectoryEmbedDefinition definition, bool enabledByDefault, RemoteConfiguration? remote = null)
    : DocumentedEmbedSource(definition.Id, definition.Name, enabledByDefault: enabledByDefault, remote: remote)
{
    internal static DirectoryEmbedDefinition Viduki => DocumentedPlayerRoutes.Viduki;
    internal static DirectoryEmbedDefinition FrameXTv => DocumentedPlayerRoutes.FrameXTv;
    internal static IReadOnlyList<DirectoryEmbedDefinition> All => DocumentedPlayerRoutes.All;

    internal static bool HasUnknownAudio(string? id) =>
        id == "vidlink" || id == Viduki.Id || id == FrameXTv.Id || All.Any(provider => provider.Id == id);

    internal static bool HasPlaybackEvidence(string? id) => id is "vidzee" or "cinextream" or "vidgold" or "vidly" or "helium";

    protected override Uri EmbedUrl(int id, SourceEpisode? episode) =>
        definition.Address(id, episode?.Season, episode?.Number);
}

internal sealed class WatchPageSource(DirectoryEmbedDefinition definition)
    : DocumentedEmbedSource(definition.Id, definition.Name, hasDocumentedEmbed: false,
        enabledByDefault: definition.Id is "flystream" or "cinejoy", mode: PlaybackMode.DesktopPage)
{
    protected override Uri EmbedUrl(int id, SourceEpisode? episode) =>
        definition.Address(id, episode?.Season, episode?.Number);
}

internal sealed class VivariumEmbedSource(IConfiguration config)
    : DocumentedEmbedSource(ProviderId, "Vivarium", hasDocumentedEmbed: false)
{
    internal const string ProviderId = "vivarium";
    private readonly Uri baseUrl = ReadBaseUrl(config["Vivarium:EmbedBaseUrl"] ?? "https://vivarium.st");

    // Vivarium todavía no publica estas rutas en producción. Activar solo al desplegarlas.
    protected override Uri EmbedUrl(int id, SourceEpisode? episode) => new(baseUrl, episode is null
        ? FormattableString.Invariant($"embed/movie/{id}")
        : FormattableString.Invariant($"embed/tv/{id}/{episode.Season}/{episode.Number}"));

    private static Uri ReadBaseUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0)
            throw new InvalidOperationException("Vivarium:EmbedBaseUrl debe ser una URL HTTPS sin credenciales, consulta ni fragmento.");
        return new Uri(url.AbsoluteUri.TrimEnd('/') + "/");
    }
}
