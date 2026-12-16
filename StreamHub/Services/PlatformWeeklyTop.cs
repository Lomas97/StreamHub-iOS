using StreamHub.Models;

namespace StreamHub.Services;

internal static class PlatformWeeklyTop
{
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
                var matches = await Task.WhenAll(batch.Select(async title =>
                {
                    var availability = await tmdb.GetWatchProvidersAsync(title.MediaType!, title.Id, region, ct);
                    return availability?.Flatrate?.Any(provider => provider.ProviderId == providerId) == true;
                }));
                ct.ThrowIfCancellationRequested();
                ranked.AddRange(batch.Where((_, index) => matches[index]).Take(10 - ranked.Count));
                if (ranked.Count == 10) break;
            }
            if (page >= trending.TotalPages) break;
        }
        return ranked;
    }
}
