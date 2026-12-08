using Microsoft.EntityFrameworkCore;
using StreamHub.Data;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.JSInterop;

namespace StreamHub.Services;

public sealed record CatalogNotification(string Id, string Title, string Href, DateOnly Date, string Kind);

public sealed class CatalogNotifications(ILibraryService library, ITmdbClient tmdb, IMemoryCache cache,
    ProtectedLocalStorage storage, IDbContextFactory<ApplicationDbContext> factory)
{
    private static string ReadKey(int profileId) => $"streamhub.notifications.read.{profileId}";

    public async Task<IReadOnlyList<CatalogNotification>> GetAsync(int profileId, string language, CancellationToken ct)
    {
        var key = $"notifications:{profileId}:{language}";
        if (cache.TryGetValue(key, out CatalogNotification[]? stored) && stored is not null) return stored;
        var series = await library.GetFollowedSeriesIdsAsync(profileId, ct);
        var watchlist = await library.GetWatchlistAsync(profileId, ct);
        var items = series.Distinct().Select(id => ("tv", id))
            .Concat(watchlist.Where(item => item.MediaType == "movie").Select(item => ("movie", item.TmdbId)));
        var result = new List<CatalogNotification>();
        var today = DateOnly.FromDateTime(DateTime.Today);
        foreach (var batch in items.Chunk(6))
        {
            var notifications = await Task.WhenAll(batch.Select(async item =>
            {
                try
                {
                    var detail = await tmdb.GetDetailAsync(item.Item1, item.Item2, language, ct);
                    if (detail is null) return null;
                    if (item.Item1 == "tv" && detail.LastEpisodeToAir is { } episode &&
                        DateOnly.TryParse(episode.AirDate, out var emitted) && emitted >= today.AddDays(-14) && emitted <= today)
                        return new CatalogNotification($"tv:{item.Item2}:{episode.SeasonNumber}:{episode.EpisodeNumber}",
                            $"{detail.DisplayTitle} · T{episode.SeasonNumber} E{episode.EpisodeNumber}",
                            $"/serie/{item.Item2}?season={episode.SeasonNumber}&episode={episode.EpisodeNumber}", emitted, "Episodio emitido");
                    if (item.Item1 == "movie" && DateOnly.TryParse(detail.ReleaseDate, out var release) &&
                        release >= today.AddDays(-14) && release <= today)
                        return new CatalogNotification($"movie:{item.Item2}:{release:yyyyMMdd}",
                            detail.DisplayTitle, $"/pelicula/{item.Item2}", release, "Película estrenada");
                }
                catch (TmdbException) { }
                return null;
            }));
            result.AddRange(notifications.OfType<CatalogNotification>());
        }
        ct.ThrowIfCancellationRequested();
        var ordered = result.OrderByDescending(item => item.Date).ThenBy(item => item.Title).ToArray();
        cache.Set(key, ordered, TimeSpan.FromMinutes(5));
        return ordered;
    }

    public void Invalidate(int profileId, string language) => cache.Remove($"notifications:{profileId}:{language}");

    public async Task<HashSet<string>> ReadAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var result = (await db.NotificationReceipts.AsNoTracking().Where(row => row.ProfileId == profileId)
            .Select(row => row.NotificationId).ToListAsync(ct)).ToHashSet();
        try
        {
            var previous = (await storage.GetAsync<HashSet<string>>(ReadKey(profileId))).Value;
            if (previous is { Count: > 0 })
            {
                await MarkReadAsync(profileId, previous, ct);
                result.UnionWith(previous.Where(ValidId));
                await storage.DeleteAsync(ReadKey(profileId));
            }
        }
        catch (Exception ex) when (ex is JSException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        { }
        return result;
    }

    public async Task MarkReadAsync(int profileId, IEnumerable<string> read, CancellationToken ct = default)
    {
        var ids = read.Where(ValidId).Distinct().ToArray();
        if (ids.Length == 0) return;
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var id in ids)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "NotificationReceipts" ("ProfileId", "NotificationId") VALUES ({profileId}, {id})
                ON CONFLICT ("ProfileId", "NotificationId") DO NOTHING
                """, ct);
        await transaction.CommitAsync(ct);
    }

    private static bool ValidId(string id) => id is { Length: > 0 and <= 80 } &&
        id.All(character => char.IsAsciiLetterOrDigit(character) || character == ':');
}
