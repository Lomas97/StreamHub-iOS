namespace StreamHub.Models;

public record LibraryEntry(int TmdbId, string MediaType, DateTime AddedAt);

public record ContinueItem(
    MediaSummary Media,
    string MediaType,
    string? Subtitle,
    string? ImagePath,
    double Percent,
    DateTime UpdatedAt,
    int? SeasonNumber = null,
    int? EpisodeNumber = null);

public record PlatformInfo(string Key, int ProviderId, string Name, string? Logo = null);
