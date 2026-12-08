using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StreamHub.Data;

namespace StreamHub.Services;

internal sealed class LibrarySyncEndpoint(IDbContextFactory<ApplicationDbContext> factory, IConfiguration configuration,
    LibrarySyncNotifications notifications, AvatarStore? avatars = null)
{
    internal static async Task<IResult> ExchangeAsync(HttpContext context, string profile, LibrarySyncEndpoint sync)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (context.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>() is { } statusPages)
            statusPages.Enabled = false;
        var ct = context.RequestAborted;
        if (!sync.Enabled) return Results.NotFound();
        if (!context.Request.IsHttps && !(context.Connection.RemoteIpAddress is { } address && System.Net.IPAddress.IsLoopback(address)))
            return Results.StatusCode(403);
        if (!Guid.TryParseExact(profile, "N", out _) || !sync.Authorize(profile, context.Request.Headers.Authorization.ToString()))
            return Results.Unauthorized();
        if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } body)
            body.MaxRequestBodySize = 6 * 1024 * 1024;
        LibrarySyncRequest? request;
        try { request = await context.Request.ReadFromJsonAsync<LibrarySyncRequest>(ct); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or BadHttpRequestException or InvalidOperationException)
        { return Results.BadRequest(); }
        if (!Valid(request)) return Results.BadRequest();
        LibrarySyncSnapshot? snapshot;
        try { snapshot = await sync.ApplyAsync(profile, request!, ct); }
        catch (LibrarySyncCollectionLimitException) { return Results.Conflict(); }
        return snapshot is null ? Results.NotFound() : Results.Ok(snapshot);
    }

    private bool Enabled => configuration.GetValue<bool>("Sync:Enabled");

    private bool Authorize(string profile, string authorization)
    {
        if (authorization.Length != 71 || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
            configuration[$"Sync:Profiles:{profile}:KeySha256"] is not { Length: 64 } expected) return false;
        try
        {
            return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(expected),
                SHA256.HashData(Encoding.ASCII.GetBytes(authorization[7..])));
        }
        catch (FormatException) { return false; }
    }

    private static bool Valid(LibrarySyncRequest? request) =>
        request is { List.Length: <= 12000, Progress.Length: <= 12000 } &&
        (request.Favorites is null || request.Favorites.Length <= 12000 &&
            request.Favorites.All(item => item is { Title.Valid: true }) &&
            request.Favorites.Select(item => item.Title).Distinct().Count() == request.Favorites.Length) &&
        (request.Collections is null || request.Collections.Length <= 2000 &&
            request.Collections.All(item => item is not null && (item.Before is not null || item.After is not null) &&
                (item.Before is null || item.Before.Valid && item.Before.Id == item.Id) &&
                (item.After is null || item.After.Valid && item.After.Id == item.Id)) &&
            request.Collections.Select(item => item.Id).Distinct().Count() == request.Collections.Length) &&
        (request.PlaybackLanguage is null || request.PlaybackLanguage.Valid) &&
        (request.ProfileDetails is null || request.ProfileDetails.Valid) &&
        (request.Avatar is null || request.Avatar.Valid) &&
        (request.KnownAvatarDigest is null || SyncAvatarChange.IsDigest(request.KnownAvatarDigest)) &&
        (request.Experience is null || request.Experience.Valid) &&
        LibrarySyncRules.ValidSessions(request.Sessions) && LibrarySyncRules.ValidFollows(request.SeriesFollows) &&
        (request.SessionCursor is null || SyncSessionCursor.ValidId(request.SessionCursor.After) &&
            (request.Sessions is null || request.Sessions.Length <= LibrarySyncRules.SessionPageSize)) &&
        request.List.All(item => item is { Title.Valid: true }) &&
        request.Progress.All(item => item is { Title.Valid: true } && (item.Before is not null || item.After is not null) &&
            (item.Before is null || item.Before.Valid && item.Before.Key == item.Key) &&
            (item.After is null || item.After.Valid && item.After.Key == item.Key && item.After.UpdatedAt <= DateTimeOffset.UtcNow.AddMinutes(5))) &&
        request.List.Select(item => item.Title).Distinct().Count() == request.List.Length &&
        request.Progress.Select(item => item.Key).Distinct().Count() == request.Progress.Length;

    internal async Task<LibrarySyncSnapshot?> ApplyAsync(string profile, LibrarySyncRequest request, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var owner = await db.Profiles.SingleOrDefaultAsync(item => item.SyncId == profile, ct);
        if (owner is null) return null;
        var rows = await LibrarySyncRows.ReadAsync(db, owner.Id, ct);
        var avatar = avatars is null ? null : await avatars.ReadForSyncAsync(owner.AvatarImage, ct);
        var before = rows.Snapshot(owner.SyncId, owner) with { Avatar = avatar };
        rows.Apply(db, owner.Id, request);
        var sessionResult = await LibrarySyncRows.ApplySessionsAsync(db, owner.Id, request.Sessions, ct);
        if (request.PlaybackLanguage is { } language && owner.PreferredPlaybackLanguage == language.Before)
            owner.PreferredPlaybackLanguage = language.After;
        if (request.ProfileDetails is { } details && before.ProfileDetails is { } current)
            await ApplyProfileDetailsAsync(db, owner, details.Apply(current), ct);
        if (request.Experience is { } experience)
        {
            var existing = before.Experience ?? SyncExperience.Default;
            var merged = experience.Apply(existing);
            if (!SyncExperience.Same(existing, merged))
                owner.ExperienceJson = ProfileExperienceStore.EncodeForSync(merged);
        }
        if (avatars is not null && avatar is not null && request.Avatar is { } edit &&
            avatar.Digest == edit.Before && avatar != edit.After)
        {
            owner.AvatarImage = await avatars.SaveForSyncAsync(edit.After, ct);
            avatar = edit.After;
        }
        var after = rows.Snapshot(owner.SyncId, owner) with { Avatar = avatar };
        var changes = LibrarySyncRules.Changes(before, after);
        await db.SaveChangesAsync(ct);
        var response = await LibrarySyncRows.ReadSessionPageAsync(db, owner.Id, after, request.SessionCursor,
            sessionResult.Acknowledged, ct);
        await transaction.CommitAsync(ct);
        if (before.ProfileDetails != after.ProfileDetails || before.PreferredLanguage != after.PreferredLanguage ||
            before.Avatar != after.Avatar || !SyncExperience.Same(before.Experience, after.Experience))
            notifications.PublishProfile(owner.Id);
        if (changes.List.Length > 0 || changes.Progress.Length > 0 ||
            changes.Favorites is { Length: > 0 } || changes.Collections is { Length: > 0 } || changes.SeriesFollows is { Length: > 0 } || sessionResult.Changed)
            notifications.Publish(owner.Id);
        return response.Avatar?.Digest is { } digest && string.Equals(digest, request.KnownAvatarDigest, StringComparison.OrdinalIgnoreCase)
            ? response with { Avatar = null, ConfirmedAvatarDigest = digest }
            : response;
    }

    internal static async Task ApplyProfileDetailsAsync(ApplicationDbContext db, Profile profile, SyncProfileDetails details, CancellationToken ct)
    {
        if (details.Name != profile.Name && !await db.Profiles.AnyAsync(
            other => other.Id != profile.Id && other.Name == details.Name, ct))
            profile.Name = details.Name;
        profile.Language = details.Language;
        profile.Region = details.Region;
    }
}

internal sealed class LibrarySyncRows(Dictionary<SyncTitle, WatchlistItem> list, Dictionary<SyncTitle, Favorite> favorites,
    Dictionary<(SyncTitle Title, int Season, int Episode), WatchProgress> progress, Dictionary<string, PersonalList> collections, Dictionary<int, SeriesFollow> follows)
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    internal static async Task<LibrarySyncRows> ReadAsync(ApplicationDbContext db, int profile, CancellationToken ct)
    {
        var list = (await db.WatchlistItems.Where(item => item.ProfileId == profile).ToListAsync(ct))
            .ToDictionary(item => new SyncTitle(item.MediaType, item.TmdbId));
        var progress = (await db.WatchProgress.Where(item => item.ProfileId == profile).ToListAsync(ct))
            .ToDictionary(item => (new SyncTitle(item.MediaType, item.TmdbId), item.SeasonNumber, item.EpisodeNumber));
        var favorites = (await db.Favorites.Where(item => item.ProfileId == profile).ToListAsync(ct))
            .ToDictionary(item => new SyncTitle(item.MediaType, item.TmdbId));
        var collections = (await db.PersonalLists.Where(item => item.ProfileId == profile).ToListAsync(ct))
            .ToDictionary(item => item.SyncId);
        var follows = await db.SeriesFollows.Where(item => item.ProfileId == profile).ToDictionaryAsync(item => item.TmdbId, ct);
        return new(list, favorites, progress, collections, follows);
    }

    internal LibrarySyncSnapshot Snapshot(string profile, Profile owner)
    {
        var details = new SyncProfileDetails(owner.Name, owner.Language, owner.Region);
        return new(profile, [.. list.Keys], [.. progress.Values.Select(FromRow)], owner.PreferredPlaybackLanguage,
            [.. favorites.Keys.Where(title => title.Valid)], [.. collections.Values.Select(Collection)],
            SupportsPlaybackLanguageChanges: true, ProfileDetails: details.Valid ? details : null,
            Experience: ProfileExperienceStore.ReadForSync(owner.ExperienceJson),
            SeriesFollows: [.. follows.Values.Select(item => new SyncSeriesFollow(item.TmdbId, item.Following))]);
    }

    internal static async Task<(bool Changed, SyncPlaybackSession[] Acknowledged)> ApplySessionsAsync(
        ApplicationDbContext db, int profile, SyncPlaybackSession[]? incoming, CancellationToken ct)
    {
        if (incoming is not { Length: > 0 }) return (false, []);
        var ids = incoming.Select(item => item.Id).ToArray();
        var existing = await db.PlaybackSessions.Where(item => ids.Contains(item.Id)).ToListAsync(ct);
        var occupied = existing.Where(item => item.ProfileId != profile).Select(item => item.Id).ToHashSet();
        var sessions = existing.Where(item => item.ProfileId == profile).ToDictionary(item => item.Id);
        var changed = false;
        var acknowledged = new List<SyncPlaybackSession>(incoming.Length);
        foreach (var item in incoming)
        {
            if (occupied.Contains(item.Id)) continue;
            if (sessions.TryGetValue(item.Id, out var row))
            {
                var before = Session(row);
                var merged = before.Merge(item);
                if (before != merged)
                {
                    UpdateSession(row, merged);
                    changed = true;
                }
                acknowledged.Add(merged);
                continue;
            }
            row = new PlaybackSession { Id = item.Id, ProfileId = profile, MediaType = item.Title.Type,
                TmdbId = item.Title.TmdbId, SeasonNumber = item.Season, EpisodeNumber = item.Episode };
            sessions.Add(item.Id, row);
            db.PlaybackSessions.Add(row);
            UpdateSession(row, item);
            acknowledged.Add(item);
            changed = true;
        }
        return (changed, [.. acknowledged.Where(item => item.Valid)]);
    }

    internal static async Task<LibrarySyncSnapshot> ReadSessionPageAsync(ApplicationDbContext db, int profile,
        LibrarySyncSnapshot snapshot, SyncSessionCursor? cursor, SyncPlaybackSession[] acknowledged, CancellationToken ct)
    {
        const int legacyLimit = 12000;
        var limit = cursor is null ? legacyLimit : LibrarySyncRules.SessionPageSize;
        var after = cursor?.After ?? "";
        var rows = await db.PlaybackSessions.FromSqlInterpolated($"""
            SELECT * FROM "PlaybackSessions"
            WHERE "ProfileId" = {profile} AND "Id" > {after}
                AND length("Id") = 32 AND "Id" NOT GLOB '*[^0-9a-f]*'
                AND "Id" <> '00000000000000000000000000000000'
            ORDER BY "Id"
            LIMIT {limit + 1}
            """).AsNoTracking().ToListAsync(ct);
        var more = rows.Count > limit;
        if (cursor is null && more) return snapshot with { Sessions = null };
        if (more) rows.RemoveAt(limit);
        return snapshot with
        {
            Sessions = [.. rows.Select(Session).Where(item => item.Valid)],
            SessionPage = cursor is null ? null : new(more ? rows[^1].Id : null, acknowledged)
        };
    }

    private static void UpdateSession(PlaybackSession row, SyncPlaybackSession session)
    {
        row.StartedAt = session.StartedAt.UtcDateTime;
        row.LastActivity = session.LastActivity.UtcDateTime;
        row.EffectiveSeconds = session.EffectiveSeconds;
        row.Completed = session.Completed;
        row.Deleted = session.Deleted;
    }

    private static SyncPlaybackSession Session(PlaybackSession item) => new(item.Id, new(item.MediaType, item.TmdbId),
        item.SeasonNumber, item.EpisodeNumber, new(DateTime.SpecifyKind(item.StartedAt, DateTimeKind.Utc)),
        new(DateTime.SpecifyKind(item.LastActivity, DateTimeKind.Utc)), item.EffectiveSeconds, item.Completed, item.Deleted);

    internal void Apply(ApplicationDbContext db, int profile, LibrarySyncRequest request)
    {
        foreach (var change in request.List)
        {
            if (change.Present && !list.ContainsKey(change.Title))
            {
                var item = new WatchlistItem { ProfileId = profile, TmdbId = change.Title.TmdbId, MediaType = change.Title.Type };
                list.Add(change.Title, item);
                db.WatchlistItems.Add(item);
            }
            else if (!change.Present && list.Remove(change.Title, out var removed)) db.WatchlistItems.Remove(removed);
        }
        foreach (var change in request.Favorites ?? [])
        {
            if (change.Present && !favorites.ContainsKey(change.Title))
            {
                var item = new Favorite { ProfileId = profile, TmdbId = change.Title.TmdbId, MediaType = change.Title.Type };
                favorites.Add(change.Title, item);
                db.Favorites.Add(item);
            }
            else if (!change.Present && favorites.Remove(change.Title, out var removed)) db.Favorites.Remove(removed);
        }
        if (request.Collections is { Length: > 0 }) ApplyCollections(db, profile, request.Collections);
        foreach (var change in request.SeriesFollows ?? [])
        {
            if (!follows.TryGetValue(change.TmdbId, out var item))
            {
                item = new SeriesFollow { ProfileId = profile, TmdbId = change.TmdbId };
                follows.Add(item.TmdbId, item);
                db.SeriesFollows.Add(item);
            }
            item.Following = change.Following;
        }
        foreach (var change in request.Progress)
        {
            progress.TryGetValue(change.Key, out var row);
            var current = row is null ? null : FromRow(row);
            var result = LibrarySyncRules.Resolve(current, change.Before, change.After);
            if (LibrarySyncRules.SamePosition(current, result)) continue;
            if (result is null)
            {
                db.WatchProgress.Remove(row!);
                progress.Remove(change.Key);
                continue;
            }
            if (row is null)
            {
                row = new WatchProgress { ProfileId = profile, TmdbId = change.Title.TmdbId, MediaType = change.Title.Type,
                    SeasonNumber = change.Season, EpisodeNumber = change.Episode };
                progress.Add(change.Key, row);
                db.WatchProgress.Add(row);
            }
            row.Watched = result.Watched;
            row.PositionPercent = result.Watched ? 100 : result.Percent;
            row.PositionSeconds = result.Seconds;
            row.DurationSeconds = result.Duration;
            row.HiddenFromContinue = result.Hidden;
            row.UpdatedAt = result.UpdatedAt.UtcDateTime;
            row.ResetAt = result.ResetAt?.UtcDateTime ?? row.ResetAt;
        }
    }

    private void ApplyCollections(ApplicationDbContext db, int profile, SyncCollectionChange[] changes)
    {
        var reserved = collections.Values.Select(row => row.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            collections.TryGetValue(change.Id, out var row);
            var current = row is null ? null : Collection(row);
            var resolved = LibrarySyncRules.ResolveCollection(current, change);
            if (LibrarySyncRules.SameCollection(current, resolved)) continue;
            if (resolved is null)
            {
                db.PersonalLists.Remove(row!);
                collections.Remove(change.Id);
                continue;
            }

            var existing = row is null ? [] : ReadItems(row).ToDictionary(item => new SyncTitle(item.MediaType, item.TmdbId));
            if (row is null)
            {
                row = new PersonalList { ProfileId = profile, SyncId = change.Id };
                collections.Add(change.Id, row);
                db.PersonalLists.Add(row);
            }
            if (row.Name != resolved.Name)
            {
                var name = resolved.Name;
                for (var index = 2; !reserved.Add(name); index++)
                {
                    var suffix = $" ({index})";
                    name = resolved.Name[..Math.Min(resolved.Name.Length, 60 - suffix.Length)].TrimEnd() + suffix;
                }
                row.Name = name;
            }
            row.Description = resolved.Description;
            row.ItemsJson = JsonSerializer.Serialize(resolved.Items.Select(title => existing.GetValueOrDefault(title) ??
                new PersonalListItem(title.TmdbId, title.Type, DateTime.UtcNow)), Json);
        }
    }

    private static PersonalListItem[] ReadItems(PersonalList row) =>
        JsonSerializer.Deserialize<PersonalListItem[]>(row.ItemsJson, Json) ?? [];

    private static SyncCollection Collection(PersonalList row) =>
        new(row.SyncId, row.Name, row.Description, [.. ReadItems(row).Select(item => new SyncTitle(item.MediaType, item.TmdbId))]);

    private static SyncPosition FromRow(WatchProgress item) => new(new(item.MediaType, item.TmdbId), item.SeasonNumber,
        item.EpisodeNumber, item.Watched, item.PositionPercent, item.PositionSeconds, item.DurationSeconds,
        item.HiddenFromContinue, new(DateTime.SpecifyKind(item.UpdatedAt, DateTimeKind.Utc)),
        item.ResetAt is { } reset ? new(DateTime.SpecifyKind(reset, DateTimeKind.Utc)) : null);
}
