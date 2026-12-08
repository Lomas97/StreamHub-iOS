using StreamHub.Data;
using StreamHub.Models;

namespace StreamHub.Services;

public interface IMediaLookupService
{
    Task<List<MediaSummary>> GetSummariesAsync(IEnumerable<LibraryEntry> entries, string language, int max = 40, CancellationToken ct = default);
    Task<(string Label, string? Url)> GetWatchLinkAsync(string mediaType, int id, string region, IEnumerable<int> myProviderIds, CancellationToken ct = default);
}

public class MediaLookupService(ITmdbClient tmdb) : IMediaLookupService
{
    public async Task<List<MediaSummary>> GetSummariesAsync(IEnumerable<LibraryEntry> entries, string language, int max = 40, CancellationToken ct = default)
    {
        var tasks = entries.Take(max).Select(async e =>
        {
            try
            {
                var d = await tmdb.GetDetailAsync(e.MediaType, e.TmdbId, language, ct);
                if (d is not null) d.MediaType = e.MediaType;
                return (MediaSummary?)d;
            }
            catch (TmdbException) { return null; }
        });
        var all = await Task.WhenAll(tasks);
        return all.Where(x => x is not null).Select(x => x!).ToList();
    }

    public async Task<(string Label, string? Url)> GetWatchLinkAsync(string mediaType, int id, string region, IEnumerable<int> myProviderIds, CancellationToken ct = default)
    {
        var rp = await tmdb.GetWatchProvidersAsync(mediaType, id, region, ct);
        if (rp is null) return ("Dónde ver", null);
        var mine = myProviderIds.ToHashSet();
        var flat = rp.Flatrate ?? [];
        var pick = flat.FirstOrDefault(p => mine.Contains(p.ProviderId)) ?? flat.FirstOrDefault();
        return pick is not null ? ($"Ver en {pick.ProviderName}", rp.Link) : ("Dónde ver", rp.Link);
    }
}
