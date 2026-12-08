using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StreamHub.Data;

namespace StreamHub.Services;

internal sealed class LibrarySyncLocalStore(IDbContextFactory<ApplicationDbContext> factory,
    LibrarySyncNotifications notifications, AvatarStore? avatars = null)
{
    internal sealed record Exchange(int LocalProfile, string BaselineStamp, string? LinkStamp,
        LibrarySyncSnapshot Sent, LibrarySyncRequest Changes, string? NextLocalSessionId);

    private sealed record Baseline(LibrarySyncSnapshot Snapshot, string? LocalName, bool KeepLocalName, string? LocalSessionCursor);

    internal async Task<Exchange?> CaptureAsync(int localProfile, string remoteProfile, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var profile = await db.Profiles.FindAsync([localProfile], ct);
        if (profile is null) return null;
        var stamp = profile.SyncBaselineJson ?? "";
        var baseline = ReadBaseline(stamp);
        var confirmed = baseline?.Snapshot.Profile == remoteProfile ? baseline.Snapshot : null;
        var rows = await LibrarySyncRows.ReadAsync(db, localProfile, ct);
        var snapshot = rows.Snapshot(remoteProfile, profile) with
        {
            Avatar = avatars is null ? null : await avatars.ReadForSyncAsync(profile.AvatarImage, ct)
        };
        var localPage = await LibrarySyncRows.ReadSessionPageAsync(db, localProfile, snapshot,
            new(confirmed is null ? null : baseline?.LocalSessionCursor), [], ct);
        snapshot = snapshot with { Sessions = localPage.Sessions };
        var outgoing = snapshot;
        if (confirmed?.ProfileDetails is { } remoteDetails && snapshot.ProfileDetails is { } localDetails &&
            baseline?.LocalName == localDetails.Name)
            outgoing = snapshot with { ProfileDetails = localDetails with { Name = remoteDetails.Name } };
        var request = LibrarySyncRules.LimitSessionExchange(LibrarySyncRules.Changes(confirmed, outgoing), confirmed);
        return new(localProfile, stamp, profile.SyncClientLink, snapshot, request, localPage.SessionPage?.NextAfter);
    }

    internal async Task<bool> AcceptAsync(Exchange sent, LibrarySyncSnapshot received, CancellationToken ct)
    {
        if (received.Profile != sent.Sent.Profile) return false;
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var profile = await db.Profiles.FindAsync([sent.LocalProfile], ct);
        if (profile is null || (profile.SyncBaselineJson ?? "") != sent.BaselineStamp ||
            profile.SyncClientLink != sent.LinkStamp) return false;
        var previousBaseline = ReadBaseline(sent.BaselineStamp);
        var incomingSessions = received.Sessions;
        if (received.SessionPage is { } page)
            incomingSessions = [.. (incomingSessions ?? []).Concat(page.Acknowledged)
                .GroupBy(item => item.Id).Select(group => group.Aggregate((first, second) => first.Merge(second)))];
        received = LibrarySyncRules.ConfirmSessionPage(received, previousBaseline?.Snapshot);
        var rows = await LibrarySyncRows.ReadAsync(db, sent.LocalProfile, ct);
        var current = rows.Snapshot(received.Profile, profile) with
        {
            Avatar = avatars is null ? null : await avatars.ReadForSyncAsync(profile.AvatarImage, ct)
        };
        var merged = LibrarySyncRules.Rebase(sent.Sent, current, received with { Sessions = null });
        var changes = LibrarySyncRules.Changes(current, merged);
        rows.Apply(db, sent.LocalProfile, changes);
        var sessionResult = await LibrarySyncRows.ApplySessionsAsync(db, sent.LocalProfile, incomingSessions, ct);
        profile.PreferredPlaybackLanguage = merged.PreferredLanguage;
        var experienceChanged = merged.Experience is not null && !SyncExperience.Same(current.Experience, merged.Experience);
        if (experienceChanged) profile.ExperienceJson = ProfileExperienceStore.EncodeForSync(merged.Experience!);
        var avatarChanged = avatars is not null && current.Avatar is not null && merged.Avatar is not null &&
            current.Avatar != merged.Avatar;
        if (avatarChanged)
            profile.AvatarImage = await avatars!.SaveForSyncAsync(merged.Avatar!, ct);
        var keepLocalName = false;
        if (merged.ProfileDetails is { } details)
        {
            if (received.ProfileDetails is { } remoteDetails)
            {
                keepLocalName = sent.Changes.ProfileDetails is { } nameChange &&
                    nameChange.Before.Name != nameChange.After.Name && remoteDetails.Name != nameChange.After.Name ||
                    previousBaseline is { KeepLocalName: true } && previousBaseline.LocalName == profile.Name &&
                    previousBaseline.Snapshot.ProfileDetails?.Name == remoteDetails.Name;
                if (keepLocalName) details = details with { Name = profile.Name };
            }
            await LibrarySyncEndpoint.ApplyProfileDetailsAsync(db, profile, details, ct);
        }
        var profileChanged = current.ProfileDetails != new SyncProfileDetails(profile.Name, profile.Language, profile.Region)
            && merged.ProfileDetails is not null || current.PreferredLanguage != profile.PreferredPlaybackLanguage;
        var storedBaseline = JsonSerializer.SerializeToNode(received)!.AsObject();
        string? conflictedName = null;
        if (received.ProfileDetails is { } confirmedDetails && profile.Name != confirmedDetails.Name)
        {
            conflictedName = confirmedDetails.Name;
            storedBaseline[nameof(Baseline.LocalName)] = profile.Name;
            if (keepLocalName) storedBaseline[nameof(Baseline.KeepLocalName)] = true;
        }
        if (sent.NextLocalSessionId is { } cursor)
            storedBaseline[nameof(Baseline.LocalSessionCursor)] = cursor;
        profile.SyncBaselineJson = storedBaseline.ToJsonString();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        if (avatarChanged || experienceChanged || profileChanged ||
            GetConflictedName(sent.BaselineStamp, current.ProfileDetails?.Name) != conflictedName)
            notifications.PublishProfile(sent.LocalProfile);
        if (changes.List.Length > 0 || changes.Progress.Length > 0 || changes.Favorites is { Length: > 0 } ||
            changes.Collections is { Length: > 0 } || changes.SeriesFollows is { Length: > 0 } || sessionResult.Changed)
            notifications.Publish(sent.LocalProfile);
        return true;
    }

    internal static string? GetConflictedName(string? baseline, string? localName)
    {
        if (string.IsNullOrEmpty(baseline) || string.IsNullOrEmpty(localName)) return null;
        try
        {
            var stored = ReadBaseline(baseline);
            return stored?.LocalName == localName ? stored.Snapshot.ProfileDetails?.Name : null;
        }
        catch (JsonException) { return null; }
    }

    private static Baseline? ReadBaseline(string stamp)
    {
        if (stamp.Length == 0) return null;
        using var document = JsonDocument.Parse(stamp);
        var root = document.RootElement;
        var name = root.TryGetProperty(nameof(Baseline.LocalName), out var value) ? value.GetString() : null;
        var keepName = root.TryGetProperty(nameof(Baseline.KeepLocalName), out var keep) && keep.GetBoolean();
        var cursor = root.TryGetProperty(nameof(Baseline.LocalSessionCursor), out var sessionCursor) ? sessionCursor.GetString() : null;
        return root.Deserialize<LibrarySyncSnapshot>() is { } snapshot ? new(snapshot, name, keepName, cursor) : null;
    }
}
