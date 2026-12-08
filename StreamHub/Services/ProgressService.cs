using Microsoft.EntityFrameworkCore;
using StreamHub.Data;
using StreamHub.Models;

namespace StreamHub.Services;

public sealed record PlaybackPosition(double Percent, double? Seconds, double? Duration);
public sealed record PlaybackHistoryEntry(int TmdbId, string MediaType, int Season, int Episode, bool Watched,
    double Percent, DateTime UpdatedAt, bool HiddenFromContinue);

public interface IProgressService
{
    Task<HashSet<(int Season, int Episode)>> GetWatchedEpisodesAsync(int profileId, int tvId, CancellationToken ct = default);
    Task SetEpisodeWatchedAsync(int profileId, int tvId, int season, int episode, bool watched, CancellationToken ct = default);
    Task SetSeasonWatchedAsync(int profileId, int tvId, int season, IEnumerable<int> episodes, bool watched, CancellationToken ct = default);
    Task SetEpisodesWatchedAsync(int profileId, int tvId, IEnumerable<(int Season, int Episode)> episodes, bool watched,
        CancellationToken ct = default);
    Task<double> GetMoviePercentAsync(int profileId, int movieId, CancellationToken ct = default);
    Task SetMoviePercentAsync(int profileId, int movieId, double percent, CancellationToken ct = default);
    Task<double> GetPlaybackPercentAsync(int profileId, int tmdbId, string type, int season, int episode);
    Task<PlaybackPosition?> GetPlaybackPositionAsync(int profileId, int tmdbId, string type, int season, int episode);
    Task SavePlaybackAsync(int profileId, int tmdbId, string type, int season, int episode, double percent,
        double? seconds = null, double? duration = null, string? sessionId = null, double effectiveSeconds = 0, DateTime? sessionStartedAt = null);
    Task<List<PlaybackSession>> GetSessionsAsync(int profileId, CancellationToken ct = default);
    Task RemoveSessionAsync(int profileId, string sessionId, CancellationToken ct = default);
    Task<List<PlaybackHistoryEntry>> GetHistoryAsync(int profileId, CancellationToken ct = default);
    Task RemoveHistoryAsync(int profileId, PlaybackHistoryEntry entry, bool keepHistory, CancellationToken ct = default);
    Task<List<ContinueItem>> GetContinueWatchingAsync(int profileId, string language, CancellationToken ct = default);
}

public class ProgressService(IDbContextFactory<ApplicationDbContext> factory, ITmdbClient tmdb) : IProgressService
{
    public async Task<HashSet<(int Season, int Episode)>> GetWatchedEpisodesAsync(int profileId, int tvId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.WatchProgress.AsNoTracking()
            .Where(x => x.ProfileId == profileId && x.TmdbId == tvId && x.MediaType == MediaTypes.Tv && x.Watched)
            .Select(x => new { x.SeasonNumber, x.EpisodeNumber }).ToListAsync(ct);
        return rows.Select(r => (r.SeasonNumber, r.EpisodeNumber)).ToHashSet();
    }

    public async Task SetEpisodeWatchedAsync(int profileId, int tvId, int season, int episode, bool watched, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await UpsertAsync(db, profileId, tvId, MediaTypes.Tv, season, episode, watched, watched ? 100 : 0, ct);
        await db.SaveChangesAsync(ct);
    }

    public Task SetSeasonWatchedAsync(int profileId, int tvId, int season, IEnumerable<int> episodes, bool watched, CancellationToken ct = default) =>
        SetEpisodesWatchedAsync(profileId, tvId, episodes.Select(episode => (season, episode)), watched, ct);

    public async Task SetEpisodesWatchedAsync(int profileId, int tvId, IEnumerable<(int Season, int Episode)> episodes,
        bool watched, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        foreach (var (season, episode) in episodes.Distinct())
            await UpsertAsync(db, profileId, tvId, MediaTypes.Tv, season, episode, watched, watched ? 100 : 0, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<double> GetMoviePercentAsync(int profileId, int movieId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.WatchProgress.AsNoTracking()
            .Where(x => x.ProfileId == profileId && x.TmdbId == movieId && x.MediaType == MediaTypes.Movie)
            .Select(x => x.PositionPercent).FirstOrDefaultAsync(ct);
    }

    public async Task SetMoviePercentAsync(int profileId, int movieId, double percent, CancellationToken ct = default)
    {
        percent = Math.Clamp(percent, 0, 100);
        await using var db = await factory.CreateDbContextAsync(ct);
        await UpsertAsync(db, profileId, movieId, MediaTypes.Movie, 0, 0, percent >= 95, percent, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<double> GetPlaybackPercentAsync(int profileId, int tmdbId, string type, int season, int episode) =>
        (await GetPlaybackPositionAsync(profileId, tmdbId, type, season, episode))?.Percent ?? 0;

    public async Task<PlaybackPosition?> GetPlaybackPositionAsync(int profileId, int tmdbId, string type, int season, int episode)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.WatchProgress.AsNoTracking()
            .Where(row => row.ProfileId == profileId && row.TmdbId == tmdbId && row.MediaType == type &&
                row.SeasonNumber == season && row.EpisodeNumber == episode)
            .Select(row => new PlaybackPosition(row.PositionPercent, row.PositionSeconds, row.DurationSeconds)).FirstOrDefaultAsync();
    }

    public async Task SavePlaybackAsync(int profileId, int tmdbId, string type, int season, int episode, double percent,
        double? seconds = null, double? duration = null, string? sessionId = null, double effectiveSeconds = 0, DateTime? sessionStartedAt = null)
    {
        if (!double.IsFinite(percent) || percent <= 0) return;
        percent = Math.Min(percent, 100);
        if (seconds is not { } position || !double.IsFinite(position) || position < 0 ||
            duration is not { } length || !double.IsFinite(length) || length <= 0 || position > length)
            (seconds, duration) = (null, null);
        var completed = percent >= 95;
        var now = DateTime.UtcNow;
        await using var db = await factory.CreateDbContextAsync();
        var trackSession = Guid.TryParseExact(sessionId, "N", out _) && double.IsFinite(effectiveSeconds) &&
            effectiveSeconds is >= 0 and <= 86_400;
        await using var transaction = trackSession ? await db.Database.BeginTransactionAsync() : null;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "WatchProgress" ("ProfileId", "TmdbId", "MediaType", "SeasonNumber", "EpisodeNumber",
                "Watched", "PositionPercent", "PositionSeconds", "DurationSeconds", "HiddenFromContinue", "UpdatedAt")
            VALUES ({profileId}, {tmdbId}, {type}, {season}, {episode}, {completed}, {percent}, {seconds}, {duration}, 0, {now})
            ON CONFLICT ("ProfileId", "TmdbId", "MediaType", "SeasonNumber", "EpisodeNumber")
            DO UPDATE SET "Watched" = excluded."Watched", "PositionPercent" = excluded."PositionPercent",
                "PositionSeconds" = COALESCE(excluded."PositionSeconds", "WatchProgress"."PositionSeconds"),
                "DurationSeconds" = COALESCE(excluded."DurationSeconds", "WatchProgress"."DurationSeconds"),
                "HiddenFromContinue" = 0, "UpdatedAt" = excluded."UpdatedAt"
            WHERE ("WatchProgress"."Watched" = 0 OR excluded."Watched" = 1)
                AND ({sessionStartedAt} IS NULL OR "WatchProgress"."ResetAt" IS NULL OR "WatchProgress"."ResetAt" < {sessionStartedAt})
            """);
        if (transaction is null) return;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "PlaybackSessions" ("Id", "ProfileId", "TmdbId", "MediaType", "SeasonNumber", "EpisodeNumber",
                "StartedAt", "LastActivity", "EffectiveSeconds", "Completed")
            VALUES ({sessionId}, {profileId}, {tmdbId}, {type}, {season}, {episode}, {now}, {now}, {effectiveSeconds}, {completed})
            ON CONFLICT ("Id") DO UPDATE SET
                "LastActivity" = excluded."LastActivity",
                "EffectiveSeconds" = MAX("PlaybackSessions"."EffectiveSeconds", excluded."EffectiveSeconds"),
                "Completed" = MAX("PlaybackSessions"."Completed", excluded."Completed")
            WHERE "PlaybackSessions"."ProfileId" = excluded."ProfileId" AND "PlaybackSessions"."Deleted" = 0
            """);
        await transaction.CommitAsync();
    }

    public async Task<List<PlaybackSession>> GetSessionsAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.PlaybackSessions.AsNoTracking().Where(row => row.ProfileId == profileId && !row.Deleted)
            .OrderByDescending(row => row.LastActivity).ThenByDescending(row => row.Id).ToListAsync(ct);
    }

    public async Task RemoveSessionAsync(int profileId, string sessionId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await db.PlaybackSessions.Where(row => row.ProfileId == profileId && row.Id == sessionId && !row.Deleted)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Deleted, true), ct);
    }

    public async Task<List<PlaybackHistoryEntry>> GetHistoryAsync(int profileId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.WatchProgress.AsNoTracking()
            .Where(row => row.ProfileId == profileId && (row.Watched || row.PositionPercent > 0))
            .OrderByDescending(row => row.UpdatedAt).ThenByDescending(row => row.Id)
            .Select(row => new PlaybackHistoryEntry(row.TmdbId, row.MediaType, row.SeasonNumber, row.EpisodeNumber,
                row.Watched, row.PositionPercent, row.UpdatedAt, row.HiddenFromContinue)).ToListAsync(ct);
    }

    public async Task RemoveHistoryAsync(int profileId, PlaybackHistoryEntry entry, bool keepHistory, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var matching = db.WatchProgress.Where(row => row.ProfileId == profileId && row.TmdbId == entry.TmdbId &&
            row.MediaType == entry.MediaType && row.SeasonNumber == entry.Season && row.EpisodeNumber == entry.Episode);
        if (keepHistory)
        {
            if (entry.MediaType == MediaTypes.Tv)
                matching = db.WatchProgress.Where(row => row.ProfileId == profileId && row.TmdbId == entry.TmdbId &&
                    row.MediaType == MediaTypes.Tv);
            var now = DateTime.UtcNow;
            await matching.Where(row => !row.HiddenFromContinue)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.HiddenFromContinue, true)
                    .SetProperty(row => row.UpdatedAt, now), ct);
        }
        else
        {
            var now = DateTime.UtcNow;
            await matching.ExecuteUpdateAsync(setters => setters
                .SetProperty(row => row.Watched, false)
                .SetProperty(row => row.PositionPercent, 0)
                .SetProperty(row => row.PositionSeconds, (double?)null)
                .SetProperty(row => row.DurationSeconds, (double?)null)
                .SetProperty(row => row.HiddenFromContinue, false)
                .SetProperty(row => row.UpdatedAt, now)
                .SetProperty(row => row.ResetAt, now), ct);
        }
    }

    private static async Task UpsertAsync(ApplicationDbContext db, int profileId, int tmdbId, string type,
        int season, int episode, bool watched, double percent, CancellationToken ct)
    {
        var row = await db.WatchProgress.FirstOrDefaultAsync(x => x.ProfileId == profileId && x.TmdbId == tmdbId
            && x.MediaType == type && x.SeasonNumber == season && x.EpisodeNumber == episode, ct);
        if (row is null)
        {
            row = new WatchProgress { ProfileId = profileId, TmdbId = tmdbId, MediaType = type, SeasonNumber = season, EpisodeNumber = episode };
            db.WatchProgress.Add(row);
        }
        row.Watched = watched;
        row.PositionPercent = percent;
        row.PositionSeconds = null;
        row.DurationSeconds = null;
        row.HiddenFromContinue = false;
        row.UpdatedAt = DateTime.UtcNow;
        if (!watched && percent == 0) row.ResetAt = row.UpdatedAt;
    }

    public async Task<List<ContinueItem>> GetContinueWatchingAsync(int profileId, string language, CancellationToken ct = default)
    {
        List<WatchProgress> rows;
        await using (var db = await factory.CreateDbContextAsync(ct))
        {
            rows = await db.WatchProgress.AsNoTracking().Where(x => x.ProfileId == profileId)
                .OrderByDescending(x => x.UpdatedAt).ToListAsync(ct);
        }

        var result = new List<ContinueItem>();

        foreach (var m in rows.Where(r => r.MediaType == MediaTypes.Movie && !r.HiddenFromContinue && r.PositionPercent is > 0 and < 95))
        {
            var detail = await SafeDetailAsync(MediaTypes.Movie, m.TmdbId, language, ct);
            if (detail is null) continue;
            result.Add(new ContinueItem(detail, MediaTypes.Movie, $"{Math.Round(m.PositionPercent)} %", detail.BackdropPath, m.PositionPercent, m.UpdatedAt));
        }

        foreach (var g in rows.Where(r => r.MediaType == MediaTypes.Tv).GroupBy(r => r.TmdbId))
        {
            var recent = g.FirstOrDefault(row => row.Watched || row.PositionPercent > 0);
            if (recent?.HiddenFromContinue == true) continue;
            if (recent is { Watched: false })
            {
                var series = await SafeDetailAsync(MediaTypes.Tv, g.Key, language, ct);
                if (series is not null)
                    result.Add(new ContinueItem(series, MediaTypes.Tv,
                        $"T{recent.SeasonNumber} · E{recent.EpisodeNumber}", series.BackdropPath, recent.PositionPercent,
                        recent.UpdatedAt, recent.SeasonNumber, recent.EpisodeNumber));
                continue;
            }

            var watched = g.Where(r => r.Watched).ToList();
            if (watched.Count == 0) continue;
            var last = watched.OrderByDescending(r => r.SeasonNumber).ThenByDescending(r => r.EpisodeNumber).First();
            var updated = recent!.UpdatedAt;

            var next = await FindNextEpisodeAsync(g.Key, last.SeasonNumber, last.EpisodeNumber, language, ct);
            if (next is null) continue;
            var detail = await SafeDetailAsync(MediaTypes.Tv, g.Key, language, ct);
            if (detail is null) continue;

            var subtitle = $"T{next.SeasonNumber} · E{next.EpisodeNumber}" + (string.IsNullOrWhiteSpace(next.Name) ? "" : $" · {next.Name}");
            result.Add(new ContinueItem(detail, MediaTypes.Tv, subtitle, next.StillPath ?? detail.BackdropPath, 0, updated,
                next.SeasonNumber, next.EpisodeNumber));
        }

        return result.OrderByDescending(r => r.UpdatedAt).Take(20).ToList();
    }

    private async Task<MediaDetail?> SafeDetailAsync(string type, int id, string language, CancellationToken ct)
    {
        try { return await tmdb.GetDetailAsync(type, id, language, ct); }
        catch (TmdbException) { return null; }
    }

    private async Task<EpisodeSummary?> FindNextEpisodeAsync(int tvId, int lastSeason, int lastEpisode, string language, CancellationToken ct)
    {
        try
        {
            var detail = await tmdb.GetDetailAsync(MediaTypes.Tv, tvId, language, ct);
            if (detail?.Seasons is null) return null;
            var today = DateOnly.FromDateTime(DateTime.UtcNow);

            var season = await tmdb.GetSeasonAsync(tvId, lastSeason, language, ct);
            var next = season?.Episodes.Where(e => e.EpisodeNumber > lastEpisode).OrderBy(e => e.EpisodeNumber).FirstOrDefault();
            if (next is null)
            {
                var nextSeason = detail.Seasons.Where(s => s.SeasonNumber > lastSeason && s.EpisodeCount > 0)
                    .OrderBy(s => s.SeasonNumber).FirstOrDefault();
                if (nextSeason is null) return null;
                var sd = await tmdb.GetSeasonAsync(tvId, nextSeason.SeasonNumber, language, ct);
                next = sd?.Episodes.OrderBy(e => e.EpisodeNumber).FirstOrDefault();
            }

            if (next is null) return null;
            if (DateOnly.TryParse(next.AirDate, out var air) && air > today) return null;
            return next;
        }
        catch (TmdbException)
        {
            return null;
        }
    }
}
