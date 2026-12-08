namespace StreamHub.Services;

internal sealed class WatchlistCardState(ILibraryService library, IProgressService progress, ITmdbClient catalog)
{
    private readonly Dictionary<int, Task<HashSet<(string Type, int Id)>>> lists = [];
    private readonly SemaphoreSlim mutations = new(1);
    private readonly Dictionary<int, Task<List<PlaybackHistoryEntry>>> history = [];

    public event Action<int, string, int, bool>? Changed;
    public event Action<int, string, int>? ViewedChanged;

    internal void InvalidateProfile(int profile)
    {
        lists.Remove(profile);
        history.Remove(profile);
    }

    public async Task<bool> IsWatchedAsync(int profile, string type, int id, int season, int episode)
    {
        if (!history.TryGetValue(profile, out var task) || task.IsFaulted || task.IsCanceled)
            history[profile] = task = progress.GetHistoryAsync(profile);
        return (await task).Any(item => item is { Watched: true } && item.TmdbId == id && item.MediaType == type &&
            item.Season == season && item.Episode == episode);
    }

    public async Task SetWatchedAsync(int profile, string type, int id, int season, int episode, bool watched, string language)
    {
        await mutations.WaitAsync();
        try
        {
            if (type == "movie") await progress.SetMoviePercentAsync(profile, id, watched ? 100 : 0);
            else if (episode > 0) await progress.SetEpisodeWatchedAsync(profile, id, season, episode, watched);
            else
            {
                var detail = await catalog.GetDetailAsync("tv", id, language);
                var seasons = detail?.Seasons?.Where(item => item.SeasonNumber > 0 && item.EpisodeCount > 0).ToArray() ?? [];
                var today = DateOnly.FromDateTime(DateTime.Today);
                var aired = await Task.WhenAll(seasons.Select(async item =>
                {
                    var seasonDetail = await catalog.GetSeasonAsync(id, item.SeasonNumber, language)
                        ?? throw new InvalidOperationException("No se pudo leer una temporada.");
                    return seasonDetail.Episodes.Where(ep => DateOnly.TryParse(ep.AirDate, out var date) && date <= today)
                        .Select(ep => (item.SeasonNumber, ep.EpisodeNumber)).ToArray();
                }));
                var existing = await progress.GetWatchedEpisodesAsync(profile, id);
                var eligible = aired.SelectMany(episodes => episodes).ToHashSet();
                if (eligible.Count == 0) throw new InvalidOperationException("No hay episodios emitidos.");
                await progress.SetEpisodesWatchedAsync(profile, id, eligible.Except(existing), true);
            }
            NotifyViewed(profile, type, id);
        }
        finally { mutations.Release(); }
    }

    public void NotifyViewed(int profile, string type, int id)
    {
        history.Remove(profile);
        ViewedChanged?.Invoke(profile, type, id);
    }

    public async Task<bool> ContainsAsync(int profile, string type, int id)
    {
        if (!lists.TryGetValue(profile, out var task) || task.IsFaulted || task.IsCanceled)
            lists[profile] = task = LoadAsync(profile);
        return (await task).Contains((type, id));
    }

    public async Task<bool> ToggleAsync(int profile, int id, string type)
    {
        await mutations.WaitAsync();
        try
        {
            var added = await library.ToggleWatchlistAsync(profile, id, type);
            if (lists.TryGetValue(profile, out var task))
            {
                if (task.IsCompletedSuccessfully)
                {
                    if (added) task.Result.Add((type, id));
                    else task.Result.Remove((type, id));
                }
                else
                {
                    lists.Remove(profile);
                }
            }
            Changed?.Invoke(profile, type, id, added);
            return added;
        }
        finally { mutations.Release(); }
    }

    private async Task<HashSet<(string Type, int Id)>> LoadAsync(int profile) =>
        (await library.GetWatchlistAsync(profile)).Select(item => (item.MediaType, item.TmdbId)).ToHashSet();
}
