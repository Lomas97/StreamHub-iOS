namespace StreamHub.Services;

public sealed record SourceQuery(string Title, string? OriginalTitle, string? Year, string MediaType, string Language,
    string? OriginalLanguage = null, int? TmdbId = null, string? ImdbId = null,
    string? SpanishTitle = null, string? EnglishTitle = null, string? CatalogLanguage = null,
    string? PosterPath = null, string? BackdropPath = null, bool IsAnime = false, string? LatinTitle = null)
{
    // Castellano, original, inglés y latino (TMDb es-MX): cada web pone sus fichas con uno de ellos.
    internal string[] SearchTitles() => new[] { SpanishTitle ?? Title, OriginalTitle, EnglishTitle, LatinTitle, Title }
        .OfType<string>().Select(title => title.Trim()).Where(title => title.Length != 0)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}
public sealed record SourceMatch(string Title, string? Year, string? Locator,
    IReadOnlyList<PlaybackSource> PreparedOptions, string? ImageUrl = null, string? RawLanguages = null);
public sealed record SourceEpisode(int Season, int Number);
public enum PlaybackMode { Direct, Embed, Unavailable, DesktopPage }
public sealed record PlaybackSource(Uri? Url, PlaybackMode Mode, string? Provider,
    string? Audio, string? Subtitles, string? Quality, bool Sandbox = true, string? Error = null,
    string? LanguageCode = null, bool FromCuevana = false, string? SourceId = null, bool HasDocumentedEmbed = false,
    StreamType? Format = null, string? Referer = null);
public sealed record SourcePlayback(Uri? Page, IReadOnlyList<PlaybackSource> Options,
    string? Diagnostic = null, string? DiagnosticReport = null);

public interface IMediaSourceProvider
{
    string Id { get; }
    string Name { get; }
    bool EnabledByDefault => true;
    bool SearchesByTitle => false;
    bool Supports(string mediaType);
    Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct);
    Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct);
}
