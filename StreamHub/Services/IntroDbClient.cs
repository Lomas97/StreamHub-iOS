using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Memory;

namespace StreamHub.Services;

public sealed class IntroDbClient(HttpClient http, IMemoryCache cache, RemoteConfiguration? remote = null)
{
    public async Task<PlaybackSegment[]> FindAsync(string? imdbId, string mediaType, SourceEpisode? episode, CancellationToken ct)
    {
        if (imdbId is not { Length: 9 or 10 } || !imdbId.StartsWith("tt", StringComparison.Ordinal) ||
            !imdbId[2..].All(char.IsAsciiDigit)) return [];
        string parameters;
        if (mediaType == "movie" && episode is null) parameters = "is_movie=true";
        else if (mediaType == "tv" && episode is { Season: > 0, Number: > 0 })
            parameters = FormattableString.Invariant($"season={episode.Season}&episode={episode.Number}");
        else return [];

        var policy = remote?.For("introdb");
        if (policy is not null && !remote!.IsAvailable(policy, enabledByDefault: true, userEnabled: null)) return [];
        var endpoint = policy?.Endpoint ?? RemoteServiceEndpoints.IntroDbSegments;
        var key = $"introdb:{endpoint}:{imdbId}:{parameters}";
        if (cache.TryGetValue(key, out PlaybackSegment[]? cached) && cached is not null) return cached;
        using var timeout = policy is null ? null : CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (policy is not null) timeout!.CancelAfter(TimeSpan.FromSeconds(policy.TimeoutSeconds));
        var requestToken = timeout?.Token ?? ct;
        using var response = await http.GetAsync($"{endpoint}?imdb_id={imdbId}&{parameters}", requestToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return [];
        response.EnsureSuccessStatusCode();
        var data = await response.Content.ReadFromJsonAsync<SegmentResponse>(cancellationToken: requestToken);
        if (data is null || data.ImdbId != imdbId || data.MediaType != mediaType ||
            (episode is not null && (data.Season != episode.Season || data.Episode != episode.Number))) return [];

        var segments = new (string Kind, Entry? Data)[] { ("intro", data.Intro), ("recap", data.Recap), ("credits", data.Outro) }
            .Where(item => item.Data?.Start is not null && item.Data.End is not null)
            .Select(item => new PlaybackSegment(item.Kind, item.Data!.Start!.Value, item.Data.End!.Value))
            .Where(PlaybackSegment.IsValid).ToArray();
        cache.Set(key, segments, TimeSpan.FromHours(3));
        return segments;
    }

    private sealed record SegmentResponse(
        [property: JsonPropertyName("imdb_id")] string ImdbId,
        [property: JsonPropertyName("media_type")] string MediaType,
        int? Season, int? Episode, Entry? Intro, Entry? Recap, Entry? Outro);

    private sealed record Entry([property: JsonPropertyName("start_sec")] double? Start,
        [property: JsonPropertyName("end_sec")] double? End);
}
