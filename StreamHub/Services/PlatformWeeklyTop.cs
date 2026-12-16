using StreamHub.Models;

namespace StreamHub.Services;

internal static class PlatformWeeklyTop
{
    internal static Uri? PublicRanking(int providerId, string region) =>
        providerId == 8 ? new Uri(region == "ES" ? "https://www.netflix.com/tudum/top10/spain" :
            "https://www.netflix.com/tudum/top10/") : null;

    internal static async Task<List<T>> FilterAvailableAsync<T>(ITmdbClient tmdb, IEnumerable<T> items,
        Func<T, (string Type, int Id)> identify, int providerId, string region, int limit, CancellationToken ct)
    {
        var filtered = new List<T>();
        foreach (var batch in items.Chunk(6))
        {
            ct.ThrowIfCancellationRequested();
            var matches = await Task.WhenAll(batch.Select(async item =>
            {
                var (type, id) = identify(item);
                if (type is not ("movie" or "tv") || id <= 0) return false;
                try { return await IsOnPlatformAsync(tmdb, type, id, providerId, region, ct); }
                catch (TmdbException) when (!ct.IsCancellationRequested) { return false; }
            }));
            ct.ThrowIfCancellationRequested();
            filtered.AddRange(batch.Where((_, index) => matches[index]).Take(limit - filtered.Count));
            if (filtered.Count >= limit) break;
        }
        return filtered;
    }

    internal static async Task<CollectionSummary?> FilterSagaAsync(ITmdbClient tmdb, CollectionSummary saga,
        int providerId, string region, CancellationToken ct)
    {
        if (saga.Adult || saga.Parts.Any(part => part.Adult)) return null;
        var available = await FilterAvailableAsync(tmdb, saga.Parts,
            part => ("movie", part.Id), providerId, region, saga.Parts.Count, ct);
        if (available.Count == 0) return null;
        return new CollectionSummary
        {
            Id = saga.Id, Name = saga.Name, Title = saga.Title,
            PosterPath = saga.PosterPath, BackdropPath = saga.BackdropPath, Parts = available
        };
    }

    private static async Task<bool> IsOnPlatformAsync(ITmdbClient tmdb, string type, int id,
        int providerId, string region, CancellationToken ct)
    {
        var availability = await tmdb.GetWatchProvidersAsync(type, id, region, ct);
        return availability?.Flatrate?.Any(provider => provider.ProviderId == providerId) == true;
    }

    internal static async Task<List<MediaSummary>> LoadAsync(
        ITmdbClient tmdb, int providerId, string language, string region, CancellationToken ct)
    {
        var ranked = new List<MediaSummary>(10);
        var seen = new HashSet<(string?, int)>();
        for (var page = 1; page <= 4 && ranked.Count < 10; page++)
        {
            var trending = page == 1
                ? await tmdb.GetTrendingAsync("all", language, ct)
                : await tmdb.GetListAsync("trending/all/week", FormattableString.Invariant($"language={Uri.EscapeDataString(language)}&page={page}"), ct);

            var candidates = trending.Results.Where(title => !title.Adult && title.Id > 0 &&
                title.MediaType is ("movie" or "tv") && seen.Add((title.MediaType, title.Id)));
            foreach (var batch in candidates.Chunk(6))
            {
                ct.ThrowIfCancellationRequested();
                var matches = await Task.WhenAll(batch.Select(title =>
                    IsOnPlatformAsync(tmdb, title.MediaType!, title.Id, providerId, region, ct)));
                ct.ThrowIfCancellationRequested();
                ranked.AddRange(batch.Where((_, index) => matches[index]).Take(10 - ranked.Count));
                if (ranked.Count == 10) break;
            }
            if (page >= trending.TotalPages) break;
        }
        return ranked;
    }
}
