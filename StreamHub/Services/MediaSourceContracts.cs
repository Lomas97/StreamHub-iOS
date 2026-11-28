namespace StreamHub.Services;

public sealed record SourceQuery(string Title, string? OriginalTitle, string? Year, string MediaType, string Language,
    string? OriginalLanguage = null, int? TmdbId = null, string? ImdbId = null);
public sealed record SourceMatch(string Title, string? Year, string? Locator,
    IReadOnlyList<PlaybackSource> PreparedOptions, string? ImageUrl = null, string? RawLanguages = null);
public sealed record SourceEpisode(int Season, int Number);
public enum PlaybackMode { Direct, Embed, Unavailable }
public sealed record PlaybackSource(Uri? Url, PlaybackMode Mode, string? Provider,
    string? Audio, string? Subtitles, string? Quality, bool Sandbox = true, string? Error = null,
    string? LanguageCode = null, bool FromCuevana = false, string? SourceId = null, bool HasDocumentedEmbed = false,
    StreamType? Format = null);
public sealed record SourcePlayback(Uri? Page, IReadOnlyList<PlaybackSource> Options,
    string? Diagnostic = null, string? DiagnosticReport = null);

public interface IMediaSourceProvider
{
    string Id { get; }
    string Name { get; }
    bool EnabledByDefault => true;
    bool Supports(string mediaType);
    Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct);
    Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct);
}
