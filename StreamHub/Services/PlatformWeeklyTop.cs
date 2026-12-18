using StreamHub.Models;

namespace StreamHub.Services;

internal sealed record PlatformRanking(List<MediaSummary> Items, int WeeklyCount)
{
    internal static PlatformRanking Empty { get; } = new([], 0);
    internal bool UsesPopularity => WeeklyCount < Items.Count;
}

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
        var availability = await tmdb.GetWatchProvidersAsync(type, id, ProviderCatalog.RegionFor(providerId, region), ct);
        return availability?.Flatrate?.Any(provider => provider.ProviderId == providerId) == true;
    }

    internal static async Task<PlatformRanking> LoadAsync(
        ITmdbClient tmdb, int providerId, string language, string region, CancellationToken ct)
    {
        var ranked = new List<MediaSummary>(10);
        var seen = new HashSet<(string?, int)>();
        for (var page = 1; page <= 4 && ranked.Count < 10; page++)
        {
            TmdbPage<MediaSummary> trending;
            try
            {
                trending = page == 1
                    ? await tmdb.GetTrendingAsync("all", language, ct)
                    : await tmdb.GetListAsync("trending/all/week", FormattableString.Invariant($"language={Uri.EscapeDataString(language)}&page={page}"), ct);
            }
            catch (TmdbException) when (!ct.IsCancellationRequested) { break; }

            var candidates = trending.Results.Where(title => !title.Adult && title.Id > 0 &&
                title.MediaType is ("movie" or "tv") && seen.Add((title.MediaType, title.Id)));
            ranked.AddRange(await FilterAvailableAsync(tmdb, candidates, title => (title.MediaType!, title.Id),
                providerId, region, 10 - ranked.Count, ct));
            if (page >= trending.TotalPages) break;
        }
        var weeklyCount = ranked.Count;
        if (weeklyCount < 10)
            ranked.AddRange(await LoadPopularAsync(tmdb, providerId, language, region, ranked, ct));

        return new(ranked, weeklyCount);
    }

    private static async Task<IEnumerable<MediaSummary>> LoadPopularAsync(ITmdbClient tmdb, int providerId,
        string language, string region, List<MediaSummary> weekly, CancellationToken ct)
    {
        var included = weekly.Select(title => (title.MediaType!, title.Id)).ToHashSet();
        var pool = new List<MediaSummary>();
        var missing = 10 - weekly.Count;
        var moviesMore = true;
        var showsMore = true;
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        for (var page = 1; page <= 3 && pool.Count < missing && (moviesMore || showsMore); page++)
        {
            var movies = moviesMore ? ReadAsync("movie", "primary_release_date", page) : Task.FromResult(TmdbPage<MediaSummary>.Empty);
            var shows = showsMore ? ReadAsync("tv", "first_air_date", page) : Task.FromResult(TmdbPage<MediaSummary>.Empty);
            await Task.WhenAll(movies, shows);
            ct.ThrowIfCancellationRequested();
            var moviePage = await movies;
            var showPage = await shows;
            Collect(moviePage, "movie");
            Collect(showPage, "tv");
            moviesMore = page < moviePage.TotalPages;
            showsMore = page < showPage.TotalPages;
        }

        return pool.OrderByDescending(title => title.Popularity).ThenByDescending(title => title.VoteAverage).Take(missing);

        void Collect(TmdbPage<MediaSummary> page, string type)
        {
            foreach (var title in page.Results)
            {
                if (title.Adult || title.Id <= 0 || !included.Add((type, title.Id))) continue;
                title.MediaType = type;
                pool.Add(title);
            }
        }

        async Task<TmdbPage<MediaSummary>> ReadAsync(string type, string releaseField, int page)
        {
            try
            {
                return await tmdb.DiscoverAsync(type, language, region, providerIds: [providerId], page: page,
                    extraQuery: $"sort_by=popularity.desc&with_watch_monetization_types=flatrate&include_adult=false&{releaseField}.lte={today}", ct: ct);
            }
            catch (TmdbException) when (!ct.IsCancellationRequested) { return TmdbPage<MediaSummary>.Empty; }
        }
    }
}
