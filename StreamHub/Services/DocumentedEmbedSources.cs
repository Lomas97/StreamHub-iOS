using System.Globalization;

namespace StreamHub.Services;

internal abstract class DocumentedEmbedSource(string id, string name, bool hasDocumentedEmbed = true,
    bool enabledByDefault = true, RemoteConfiguration? remote = null) : IMediaSourceProvider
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

    public Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var parts = match.Locator?.Split('/');
        if (parts is not { Length: 2 } ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id < 1 ||
            parts[0] == "movie" && episode is not null ||
            parts[0] == "tv" && episode is not { Season: >= 0, Number: > 0 } ||
            !Supports(parts[0]))
            return Task.FromResult(new SourcePlayback(null, []));

        var local = EmbedUrl(id, episode);
        var url = remote?.EmbedBaseFor(Id) is { } endpoint
            ? new Uri(endpoint, local.PathAndQuery.TrimStart('/')) : local;
        return Task.FromResult(new SourcePlayback(null,
            [new(url, PlaybackMode.Embed, Name, null, null, null, SourceId: Id, HasDocumentedEmbed: hasDocumentedEmbed)]));
    }

    protected abstract Uri EmbedUrl(int id, SourceEpisode? episode);
}

internal sealed class RiveSource(RemoteConfiguration? remote = null)
    : DocumentedEmbedSource("rive", "Rive", enabledByDefault: false, remote: remote)
{
    protected override Uri EmbedUrl(int id, SourceEpisode? episode) => new(episode is null
        ? FormattableString.Invariant($"https://watch.rivestream.app/embed?type=movie&id={id}")
        : FormattableString.Invariant($"https://watch.rivestream.app/embed?type=tv&id={id}&season={episode.Season}&episode={episode.Number}"));
}

internal sealed class ChillflixSource(RemoteConfiguration? remote = null)
    : DocumentedEmbedSource("chillflix", "Chillflix", enabledByDefault: false, remote: remote)
{
    protected override Uri EmbedUrl(int id, SourceEpisode? episode) => new(episode is null
        ? FormattableString.Invariant($"https://www.chillflix.pw/embed/movie/{id}?autoplay=false&watchparty=false&title=false")
        : FormattableString.Invariant($"https://www.chillflix.pw/embed/tv/{id}/{episode.Season}/{episode.Number}?autoplay=false&watchparty=false&title=false"));
}

internal sealed class VidLinkEmbedSource(bool enabledByDefault = false, RemoteConfiguration? remote = null)
    : DocumentedEmbedSource("vidlink", "VidLink", enabledByDefault: enabledByDefault, remote: remote)
{
    protected override Uri EmbedUrl(int id, SourceEpisode? episode) => new(episode is null
        ? FormattableString.Invariant($"https://vidlink.pro/movie/{id}?autoplay=false")
        : FormattableString.Invariant($"https://vidlink.pro/tv/{id}/{episode.Season}/{episode.Number}?autoplay=false"));
}

internal sealed class DirectoryEmbedSource(DirectoryEmbedDefinition definition, bool enabledByDefault, RemoteConfiguration? remote = null)
    : DocumentedEmbedSource(definition.Id, definition.Name, enabledByDefault: enabledByDefault, remote: remote)
{
    internal static DirectoryEmbedDefinition Viduki { get; } = new("viduki", "Viduki", "https://www.viduki.net/",
        "https://www.viduki.net/1/movie/{0}", "https://www.viduki.net/1/tv/{0}/{1}/{2}");

    internal static DirectoryEmbedDefinition FrameXTv { get; } = new("framextv", "FrameXTV", "https://framextv.cc/api",
        "https://framextv.xyz/embed/{0}?autoplay=1&muted=1", "https://framextv.xyz/embed/{0}/{1}/{2}?autoplay=1&muted=1");

    internal static IReadOnlyList<DirectoryEmbedDefinition> All { get; } =
    [
        new("vidfast", "VidFast", "https://vidfast.vc/",
            "https://vidfast.vc/movie/{0}?autoPlay=false", "https://vidfast.vc/tv/{0}/{1}/{2}?autoPlay=false"),
        new("vidcore-org", "VidCore.org", "https://vidcore.org/",
            "https://vidcore.org/embed/movie/{0}", "https://vidcore.org/embed/tv/{0}/{1}/{2}"),
        new("vidnest", "VidNest", "https://vidnest.fun/",
            "https://vidnest.fun/movie/{0}", "https://vidnest.fun/tv/{0}/{1}/{2}"),
        new("vidsrc-sh", "VidSrc.sh", "https://vidsrc.sh/vidsrc/docs/",
            "https://vidsrc.sh/embed/movie/{0}?autoplay=0", "https://vidsrc.sh/embed/tv/{0}/{1}/{2}?autoplay=0"),
        new("mapple", "Mapple Player", "https://mappletv.uk/docs/getting-started/endpoints",
            "https://mapple.fun/watch/movie/{0}?autoPlay=false", "https://mapple.fun/watch/tv/{0}-{1}-{2}?autoPlay=false"),
        new("cinextream", "Cinextream API", "https://cinextream.cc/",
            "https://cinextream.cc/api/embed/movie/{0}?autoplay=false", "https://cinextream.cc/api/embed/tv/{0}/{1}/{2}?autoplay=false"),
        new("stellar", "Stellar API", "https://stellar.rip/en/api",
            "https://stellar.rip/en/watch/embed/movie/{0}?autoPlay=false", "https://stellar.rip/en/watch/embed/tv/{0}-{1}-{2}?autoPlay=false"),
        new("vidzee", "VidZee", "https://vidzee.wtf/",
            "https://player.vidzee.wtf/embed/movie/{0}", "https://player.vidzee.wtf/embed/tv/{0}/{1}/{2}"),
        new("vidbolt", "VidBolt", "https://vidbolt.pro/",
            "https://vidbolt.xyz/movie/{0}?autoPlay=false", "https://vidbolt.xyz/tv/{0}/{1}/{2}?autoPlay=false"),
        new("vidrock", "vidrock", "https://vidrock.net/",
            "https://vidrock.net/movie/{0}", "https://vidrock.net/tv/{0}/{1}/{2}"),
        new("vixsrc", "VixSrc", "https://vixsrc.to/",
            "https://vixsrc.to/movie/{0}?autoplay=false", "https://vixsrc.to/tv/{0}/{1}/{2}?autoplay=false")
    ];

    internal static bool HasUnknownAudio(string? id) =>
        id == "vidlink" || id == Viduki.Id || id == FrameXTv.Id || All.Any(provider => provider.Id == id);

    internal static bool HasPlaybackEvidence(string? id) => id is "vidzee" or "cinextream";

    protected override Uri EmbedUrl(int id, SourceEpisode? episode) => new(episode is null
        ? string.Format(CultureInfo.InvariantCulture, definition.Movie, id)
        : string.Format(CultureInfo.InvariantCulture, definition.Episode, id, episode.Season, episode.Number));
}

internal sealed record DirectoryEmbedDefinition(string Id, string Name, string Documentation, string Movie, string Episode);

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
