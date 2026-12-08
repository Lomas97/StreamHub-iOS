using Microsoft.EntityFrameworkCore;
using StreamHub.Data;
using StreamHub.Models;

namespace StreamHub.Services;

public interface ILibraryService
{
    Task<bool> IsInWatchlistAsync(int profileId, int tmdbId, string mediaType, CancellationToken ct = default);
    Task<bool> ToggleWatchlistAsync(int profileId, int tmdbId, string mediaType, CancellationToken ct = default);
    Task<bool> IsFavoriteAsync(int profileId, int tmdbId, string mediaType, CancellationToken ct = default);
    Task<bool> ToggleFavoriteAsync(int profileId, int tmdbId, string mediaType, CancellationToken ct = default);
    Task<List<LibraryEntry>> GetWatchlistAsync(int profileId, CancellationToken ct = default);
    Task<List<LibraryEntry>> GetFavoritesAsync(int profileId, CancellationToken ct = default);
    Task SetSeriesFollowAsync(int profileId, int tmdbId, bool following, CancellationToken ct = default);
    Task<List<int>> GetFollowedSeriesIdsAsync(int profileId, CancellationToken ct = default);
}

public class LibraryService(IDbContextFactory<ApplicationDbContext> factory) : ILibraryService
{
    public async Task<bool> IsInWatchlistAsync(int profileId, int tmdbId, string mediaType, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.WatchlistItems.AnyAsync(x => x.ProfileId == profileId && x.TmdbId == tmdbId && x.MediaType == mediaType, ct);
    }

    public async Task<bool> ToggleWatchlistAsync(int profileId, int tmdbId, string mediaType, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var item = await db.WatchlistItems.FirstOrDefaultAsync(x => x.ProfileId == profileId && x.TmdbId == tmdbId && x.MediaType == mediaType, ct);
        if (item is not null)
        {
            db.WatchlistItems.Remove(item);
            await db.SaveChangesAsync(ct);
            return false;
        }
        db.WatchlistItems.Add(new WatchlistItem { ProfileId = profileId, TmdbId = tmdbId, MediaType = mediaType });
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> IsFavoriteAsync(int profileId, int tmdbId, string mediaType, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Favorites.AnyAsync(x => x.ProfileId == profileId && x.TmdbId == tmdbId && x.MediaType == mediaType, ct);
    }

    public async Task<bool> ToggleFavoriteAsync(int profileId, int tmdbId, string mediaType, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var item = await db.Favorites.FirstOrDefaultAsync(x => x.ProfileId == profileId && x.TmdbId == tmdbId && x.MediaType == mediaType, ct);
        if (item is not null)
        {
            db.Favorites.Remove(item);
            await db.SaveChangesAsync(ct);
            return false;
        }
        db.Favorites.Add(new Favorite { ProfileId = profileId, TmdbId = tmdbId, MediaType = mediaType });
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<List<LibraryEntry>> GetWatchlistAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.WatchlistItems.AsNoTracking().Where(x => x.ProfileId == profileId)
            .OrderByDescending(x => x.AddedAt)
            .Select(x => new LibraryEntry(x.TmdbId, x.MediaType, x.AddedAt)).ToListAsync(ct);
    }

    public async Task<List<LibraryEntry>> GetFavoritesAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Favorites.AsNoTracking().Where(x => x.ProfileId == profileId)
            .OrderByDescending(x => x.AddedAt)
            .Select(x => new LibraryEntry(x.TmdbId, x.MediaType, x.AddedAt)).ToListAsync(ct);
    }

    public async Task<List<int>> GetFollowedSeriesIdsAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var a = await db.WatchlistItems.Where(x => x.ProfileId == profileId && x.MediaType == MediaTypes.Tv).Select(x => x.TmdbId).ToListAsync(ct);
        var b = await db.WatchProgress.Where(x => x.ProfileId == profileId && x.MediaType == MediaTypes.Tv).Select(x => x.TmdbId).Distinct().ToListAsync(ct);
        var choices = await db.SeriesFollows.Where(row => row.ProfileId == profileId).ToListAsync(ct);
        return a.Union(b).Union(choices.Where(row => row.Following).Select(row => row.TmdbId))
            .Except(choices.Where(row => !row.Following).Select(row => row.TmdbId)).ToList();
    }

    public async Task SetSeriesFollowAsync(int profileId, int tmdbId, bool following, CancellationToken ct = default)
    {
        if (profileId <= 0 || tmdbId <= 0) throw new ArgumentOutOfRangeException();
        await using var db = await factory.CreateDbContextAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SeriesFollows" ("ProfileId", "TmdbId", "Following") VALUES ({profileId}, {tmdbId}, {following})
            ON CONFLICT ("ProfileId", "TmdbId") DO UPDATE SET "Following" = excluded."Following"
            """, ct);
    }
}
