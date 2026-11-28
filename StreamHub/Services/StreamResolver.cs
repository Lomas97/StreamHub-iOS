namespace StreamHub.Services;

public enum StreamType { Hls, Mp4 }

public sealed record StreamTrack(string Id, string Label, string? Language = null, Uri? Url = null, string? Format = null);

public sealed record StreamSource(string ProviderId, Uri Url, StreamType StreamType, string? Quality = null,
    string? Language = null, IReadOnlyList<StreamTrack>? AudioTracks = null,
    IReadOnlyList<StreamTrack>? SubtitleTracks = null, IReadOnlyDictionary<string, string>? Headers = null,
    DateTimeOffset? ExpirationTime = null, string? Server = null);

public sealed record StreamRequest(int TmdbId, string MediaType, int? Season = null, int? Episode = null);

public interface IStreamProvider
{
    string Id { get; }
    bool CanResolve { get; }
    Task<IReadOnlyList<StreamSource>> ResolveAsync(StreamRequest request, CancellationToken cancellationToken);
}

public sealed class StreamResolver(IEnumerable<IStreamProvider> providers, ILogger<StreamResolver> logger)
{
    public static IReadOnlyList<string> Candidates { get; } = Array.AsReadOnly(
        new[] { "Hermes", "Eos", "Hello", "Tyche", "Calliope", "Poseidon", "Hemera", "Hades", "Iris", "Leto",
            "Phoebe", "Nyx", "Orion", "Theia", "Aether", "Demeter", "Themis", "Hyperion", "Hebe", "Rhea" });

    public async Task<IReadOnlyList<StreamSource>> ResolveAsync(StreamRequest request, CancellationToken ct)
    {
        if (request.TmdbId <= 0 || request.MediaType switch
            {
                "movie" => request.Season is not null || request.Episode is not null,
                "tv" => request.Season is not >= 0 || request.Episode is not > 0,
                _ => true
            }) return [];

        var batches = await Task.WhenAll(providers.Where(provider => provider.CanResolve)
            .Select(provider => ResolveProviderAsync(provider, request, ct)));
        ct.ThrowIfCancellationRequested();
        return batches.SelectMany(batch => batch).ToArray();
    }

    private async Task<IReadOnlyList<StreamSource>> ResolveProviderAsync(
        IStreamProvider provider, StreamRequest request, CancellationToken ct)
    {
        try
        {
            var sources = await provider.ResolveAsync(request, ct);
            var now = DateTimeOffset.UtcNow;
            return sources.Where(source => source.ProviderId == provider.Id && IsHttps(source.Url) &&
                    source.StreamType is StreamType.Hls or StreamType.Mp4 &&
                    source.Headers is not { Count: > 0 } &&
                    (source.ExpirationTime is null || source.ExpirationTime > now))
                .Select(source => source with
                {
                    SubtitleTracks = source.SubtitleTracks?.Where(track =>
                        track.Url is null || IsHttps(track.Url)).ToArray()
                }).ToArray();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogWarning("No se pudieron resolver fuentes de {Provider}: {ErrorType}", provider.Id, exception.GetType().Name);
            return [];
        }
    }

    private static bool IsHttps(Uri url) => url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps &&
        url.UserInfo.Length == 0;
}
