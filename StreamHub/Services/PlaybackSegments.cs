using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using Microsoft.JSInterop;

namespace StreamHub.Services;

public sealed class PlaybackSegments(ProtectedLocalStorage storage)
{
    private static string Key(int profileId, int tmdbId, string mediaType, SourceEpisode? episode) =>
        FormattableString.Invariant($"streamhub.segments.{profileId}.{mediaType}.{tmdbId}.{episode?.Season ?? 0}.{episode?.Number ?? 0}");

    public async Task<PlaybackSegment[]> GetAsync(int profileId, int tmdbId, string mediaType, SourceEpisode? episode)
    {
        try
        {
            var stored = await storage.GetAsync<PlaybackSegment[]>(Key(profileId, tmdbId, mediaType, episode));
            return (stored.Value ?? []).Where(IsValid).ToArray();
        }
        catch (Exception ex) when (ex is JSException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        { return []; }
    }

    public ValueTask SaveAsync(int profileId, int tmdbId, string mediaType, SourceEpisode? episode, PlaybackSegment[] segments)
    {
        if (segments.Length > 3 || segments.Any(segment => !IsValid(segment)) ||
            segments.Select(segment => segment.Kind).Distinct().Count() != segments.Length)
            throw new InvalidOperationException("Cada intervalo debe tener un inicio y un final válidos.");
        return storage.SetAsync(Key(profileId, tmdbId, mediaType, episode), segments);
    }

    public static bool IsValid(PlaybackSegment? segment) => PlaybackSegment.IsValid(segment);
}
