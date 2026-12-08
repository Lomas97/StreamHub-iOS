using System.Text.Json.Serialization;

namespace StreamHub.Services;

public sealed record SyncTitle(string Type, int TmdbId)
{
    [JsonIgnore] public bool Valid => Type is "movie" or "tv" && TmdbId > 0;
}

public sealed record SyncPosition(SyncTitle Title, int Season, int Episode, bool Watched, double Percent,
    double? Seconds, double? Duration, bool Hidden, DateTimeOffset UpdatedAt, DateTimeOffset? ResetAt = null)
{
    [JsonIgnore] public bool Valid => Title is { Valid: true } && (Title.Type == "movie" ? Season == 0 && Episode == 0 : Season >= 0 && Episode > 0)
        && double.IsFinite(Percent) && Percent is >= 0 and <= 100
        && (Seconds is null || double.IsFinite(Seconds.Value) && Seconds >= 0)
        && (Duration is null || double.IsFinite(Duration.Value) && Duration > 0)
        && (Seconds is null || Duration is null || Seconds <= Duration) && (ResetAt is null || ResetAt <= UpdatedAt);
    [JsonIgnore] public (SyncTitle Title, int Season, int Episode) Key => (Title, Season, Episode);
}

public sealed record SyncListChange(SyncTitle Title, bool Present);
public sealed record SyncProgressChange(SyncTitle Title, int Season, int Episode, SyncPosition? Before, SyncPosition? After)
{
    [JsonIgnore] public (SyncTitle Title, int Season, int Episode) Key => (Title, Season, Episode);
}

public sealed record SyncCollection(string Id, string Name, string Description, SyncTitle[] Items)
{
    [JsonIgnore] public bool Valid => Guid.TryParseExact(Id, "N", out var id) && id != Guid.Empty &&
        Id == id.ToString("N") && Name is { Length: > 0 and <= 60 } && Name.Trim() == Name &&
        Description is { Length: <= 500 } && Items is { Length: <= 300 } &&
        Items.All(item => item is { Valid: true }) && Items.Distinct().Count() == Items.Length;
}

internal sealed class LibrarySyncCollectionLimitException : InvalidOperationException;

public sealed record SyncCollectionChange(string Id, SyncCollection? Before, SyncCollection? After);

public sealed record SyncPlaybackLanguageChange(string? Before, string? After)
{
    [JsonIgnore] public bool Valid => Before != After &&
        (Before is null || PlaybackLanguage.IsPreference(Before)) &&
        (After is null || PlaybackLanguage.IsPreference(After));
}

public sealed record SyncProfileDetails(string Name, string Language, string Region)
{
    [JsonIgnore] public bool Valid =>
        Name is { Length: > 0 and <= 50 } && Name.Trim() == Name && !Name.Any(char.IsControl) &&
        Language is { Length: >= 2 and <= 10 } && Language.Split('-').All(part =>
            part.Length is >= 2 and <= 8 && part.All(char.IsAsciiLetterOrDigit)) &&
        Region is { Length: 2 } && Region.All(char.IsAsciiLetterUpper);
}

public sealed record SyncProfileDetailsChange(SyncProfileDetails Before, SyncProfileDetails After)
{
    [JsonIgnore] public bool Valid => Before is { Valid: true } && After is { Valid: true } && Before != After;

    internal SyncProfileDetails Apply(SyncProfileDetails current) =>
        new(current.Name == Before.Name ? After.Name : current.Name,
            current.Language == Before.Language ? After.Language : current.Language,
            current.Region == Before.Region ? After.Region : current.Region);
}

public sealed record SyncAvatar(string? Photo)
{
    internal const int MaxBytes = 2 * 1024 * 1024;

    [JsonIgnore] public bool Valid => Photo is null || TryRead(out _, out _);

    internal bool TryRead(out byte[] bytes, out string extension)
    {
        bytes = [];
        extension = "";
        if (Photo is null || Photo.Length > (MaxBytes + 2) / 3 * 4 + 30) return false;
        var comma = Photo.IndexOf(',');
        if (comma < 0) return false;
        extension = Photo[..comma] switch
        {
            "data:image/png;base64" => ".png",
            "data:image/jpeg;base64" => ".jpg",
            "data:image/webp;base64" => ".webp",
            _ => ""
        };
        if (extension.Length == 0) return false;
        try { bytes = Convert.FromBase64String(Photo[(comma + 1)..]); }
        catch (FormatException) { return false; }
        if (bytes.Length > MaxBytes) return false;
        ReadOnlySpan<byte> content = bytes;
        return extension switch
        {
            ".png" => content.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
            ".jpg" => content.StartsWith(new byte[] { 255, 216, 255 }),
            ".webp" => content.Length >= 12 && content.StartsWith("RIFF"u8) && content[8..].StartsWith("WEBP"u8),
            _ => false
        };
    }

    internal string? Digest => Photo is null ? null : Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(Photo)));
}

public sealed record SyncAvatarChange(string? Before, SyncAvatar After)
{
    [JsonIgnore] public bool Valid => After is { Valid: true } &&
        (Before is null || IsDigest(Before));

    internal static bool IsDigest(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

public sealed record SyncHomeSection(string Id, bool Visible);

public sealed record SyncExperience(string? Audio, string? Subtitles, bool SkipSegments, SyncHomeSection[] Sections, int? AutoNextSeconds = null)
{
    internal static SyncExperience Default { get; } = new(null, null, true, []);

    [JsonIgnore] public bool Valid =>
        (Audio is null || PlaybackLanguage.IsPreference(Audio)) &&
        (Subtitles is null or "off" or "es" or "en" or "fr" or "pt") &&
        (AutoNextSeconds is null || ValidAutoNext(AutoNextSeconds)) &&
        Sections is { Length: <= 32 } && Sections.All(item => item?.Id is { Length: > 0 and <= 32 } &&
            item.Id.All(value => char.IsAsciiLetterOrDigit(value) || value == '-')) &&
        Sections.Select(item => item.Id).Distinct().Count() == Sections.Length;

    internal static bool Same(SyncExperience? left, SyncExperience? right) =>
        left == right || left is not null && right is not null &&
        left.Audio == right.Audio && left.Subtitles == right.Subtitles &&
        left.SkipSegments == right.SkipSegments && left.Sections.SequenceEqual(right.Sections) &&
        left.AutoNextSeconds == right.AutoNextSeconds;

    internal static bool ValidAutoNext(int? seconds) => seconds is 0 or 5 or 10 or 20;
}

public sealed record SyncExperienceChange(SyncExperience Before, SyncExperience After)
{
    [JsonIgnore] public bool Valid => Before is { Valid: true } && After is { Valid: true } && !SyncExperience.Same(Before, After);

    internal SyncExperience Apply(SyncExperience current) => new(
        current.Audio == Before.Audio ? After.Audio : current.Audio,
        current.Subtitles == Before.Subtitles ? After.Subtitles : current.Subtitles,
        current.SkipSegments == Before.SkipSegments ? After.SkipSegments : current.SkipSegments,
        current.Sections.SequenceEqual(Before.Sections) ? After.Sections : current.Sections,
        current.AutoNextSeconds == Before.AutoNextSeconds ? After.AutoNextSeconds ?? current.AutoNextSeconds : current.AutoNextSeconds);

    internal SyncExperience Rebase(SyncExperience confirmed) => new(
        Before.Audio == After.Audio ? confirmed.Audio : After.Audio,
        Before.Subtitles == After.Subtitles ? confirmed.Subtitles : After.Subtitles,
        Before.SkipSegments == After.SkipSegments ? confirmed.SkipSegments : After.SkipSegments,
        Before.Sections.SequenceEqual(After.Sections) ? confirmed.Sections : After.Sections,
        Before.AutoNextSeconds == After.AutoNextSeconds ? confirmed.AutoNextSeconds : After.AutoNextSeconds);
}

public sealed record SyncPlaybackSession(string Id, SyncTitle Title, int Season, int Episode, DateTimeOffset StartedAt,
    DateTimeOffset LastActivity, double EffectiveSeconds, bool Completed, bool Deleted = false)
{
    [JsonIgnore] public bool Valid =>
        Guid.TryParseExact(Id, "N", out var id) && id != Guid.Empty && Id == id.ToString("N") &&
        Title is { Valid: true } && (Title.Type == "movie" ? Season == 0 && Episode == 0 : Season >= 0 && Episode > 0) &&
        StartedAt <= LastActivity && LastActivity <= DateTimeOffset.UtcNow.AddMinutes(5) &&
        double.IsFinite(EffectiveSeconds) && EffectiveSeconds is >= 0 and <= 86_400;

    internal SyncPlaybackSession Merge(SyncPlaybackSession incoming) =>
        Id != incoming.Id || Title != incoming.Title || Season != incoming.Season || Episode != incoming.Episode
            ? this
            : this with
            {
                StartedAt = StartedAt <= incoming.StartedAt ? StartedAt : incoming.StartedAt,
                LastActivity = LastActivity >= incoming.LastActivity ? LastActivity : incoming.LastActivity,
                EffectiveSeconds = Math.Max(EffectiveSeconds, incoming.EffectiveSeconds),
                Completed = Completed || incoming.Completed,
                Deleted = Deleted || incoming.Deleted
            };
}

public sealed record SyncSessionCursor(string? After)
{
    internal static bool ValidId(string? value) =>
        value is null || Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty && value == id.ToString("N");
}

public sealed record SyncSessionPage(string? NextAfter, SyncPlaybackSession[] Acknowledged);

public sealed record SyncSeriesFollow(int TmdbId, bool Following);

public sealed record LibrarySyncRequest(SyncListChange[] List, SyncProgressChange[] Progress, SyncListChange[]? Favorites = null, SyncCollectionChange[]? Collections = null, SyncPlaybackLanguageChange? PlaybackLanguage = null, SyncProfileDetailsChange? ProfileDetails = null, SyncAvatarChange? Avatar = null, string? KnownAvatarDigest = null, SyncExperienceChange? Experience = null, SyncPlaybackSession[]? Sessions = null, SyncSessionCursor? SessionCursor = null, SyncSeriesFollow[]? SeriesFollows = null);
public sealed record LibrarySyncSnapshot(string Profile, SyncTitle[] List, SyncPosition[] Progress, string? PreferredLanguage, SyncTitle[]? Favorites = null, SyncCollection[]? Collections = null, bool SupportsPlaybackLanguageChanges = false, SyncProfileDetails? ProfileDetails = null, SyncAvatar? Avatar = null, string? ConfirmedAvatarDigest = null, SyncExperience? Experience = null, SyncPlaybackSession[]? Sessions = null, SyncSessionPage? SessionPage = null, SyncSeriesFollow[]? SeriesFollows = null);

public static class LibrarySyncRules
{
    internal const int SessionPageSize = 256;

    public static LibrarySyncRequest Changes(LibrarySyncSnapshot? baseline, LibrarySyncSnapshot current)
    {
        var oldList = baseline?.List.ToHashSet() ?? [];
        var newList = current.List.ToHashSet();
        var oldProgress = baseline?.Progress.ToDictionary(item => item.Key) ?? [];
        var newProgress = current.Progress.ToDictionary(item => item.Key);
        return new(
            [.. oldList.Union(newList).Where(key => oldList.Contains(key) != newList.Contains(key))
                .Select(key => new SyncListChange(key, newList.Contains(key)))],
            [.. oldProgress.Keys.Union(newProgress.Keys)
                .Where(key => !SamePosition(oldProgress.GetValueOrDefault(key), newProgress.GetValueOrDefault(key)))
                .Select(key => new SyncProgressChange(key.Title, key.Season, key.Episode,
                    oldProgress.GetValueOrDefault(key), newProgress.GetValueOrDefault(key)))],
            current.Favorites is null ? null : MembershipChanges(baseline?.Favorites, current.Favorites),
            CollectionChanges(baseline?.Collections, current.Collections),
            LanguageChange(baseline, current),
            baseline?.ProfileDetails is { } before && current.ProfileDetails is { } after && before != after
                ? new(before, after) : null,
            current.Avatar is { } avatar && avatar.Photo != baseline?.Avatar?.Photo
                ? new(baseline?.Avatar?.Digest, avatar) : null,
            current.Avatar?.Digest,
            current.Experience is { } experience && !SyncExperience.Same(baseline?.Experience ?? SyncExperience.Default, experience)
                ? new(baseline?.Experience ?? SyncExperience.Default, experience) : null,
            SessionChanges(baseline?.Sessions, current.Sessions),
            SeriesFollows: FollowChanges(baseline?.SeriesFollows, current.SeriesFollows));
    }

    internal static LibrarySyncSnapshot? RestoreConfirmedAvatar(LibrarySyncSnapshot received, SyncAvatar? sent)
    {
        if (received.ConfirmedAvatarDigest is not { } digest) return received;
        if (received.Avatar is not null || !string.Equals(digest, sent?.Digest, StringComparison.OrdinalIgnoreCase))
            return null;
        return received with { Avatar = sent, ConfirmedAvatarDigest = null };
    }

    public static LibrarySyncSnapshot Rebase(LibrarySyncSnapshot sent, LibrarySyncSnapshot current, LibrarySyncSnapshot received)
    {
        var pending = Changes(sent, current);
        var list = received.List.ToHashSet();
        foreach (var change in pending.List)
            if (change.Present) list.Add(change.Title); else list.Remove(change.Title);

        var progress = received.Progress.ToDictionary(item => item.Key);
        foreach (var change in pending.Progress)
        {
            var merged = Resolve(progress.GetValueOrDefault(change.Key), change.Before, change.After);
            if (merged is null) progress.Remove(change.Key); else progress[change.Key] = merged;
        }
        var favorites = received.Favorites is null ? current.Favorites : received.Favorites;
        if (received.Favorites is not null && pending.Favorites is { Length: > 0 })
        {
            var members = received.Favorites.ToHashSet();
            foreach (var change in pending.Favorites)
                if (change.Present) members.Add(change.Title); else members.Remove(change.Title);
            favorites = [.. members];
        }
        var collections = received.Collections ?? current.Collections;
        if (received.Collections is not null && pending.Collections is { Length: > 0 })
        {
            var members = received.Collections.ToDictionary(item => item.Id);
            foreach (var change in pending.Collections)
            {
                var merged = ResolveCollection(members.GetValueOrDefault(change.Id), change);
                if (merged is null) members.Remove(change.Id); else members[change.Id] = merged;
            }
            collections = [.. members.Values];
        }
        var language = current.PreferredLanguage;
        if (sent.PreferredLanguage == current.PreferredLanguage &&
            (received.SupportsPlaybackLanguageChanges || language is null && PlaybackLanguage.IsPreference(received.PreferredLanguage)))
            language = received.PreferredLanguage;
        var details = current.ProfileDetails;
        if (received.ProfileDetails is { } confirmed)
        {
            if (sent.ProfileDetails is { } original && details is { } local)
                details = new(
                    local.Name == original.Name ? confirmed.Name : local.Name,
                    local.Language == original.Language ? confirmed.Language : local.Language,
                    local.Region == original.Region ? confirmed.Region : local.Region);
            else
                details = confirmed;
        }
        var experience = received.Experience ?? current.Experience;
        if (received.Experience is { } confirmedExperience && current.Experience is { } localExperience &&
            !SyncExperience.Same(sent.Experience, localExperience))
            experience = new SyncExperienceChange(sent.Experience ?? SyncExperience.Default, localExperience).Rebase(confirmedExperience);
        if (experience is { AutoNextSeconds: null } && current.Experience?.AutoNextSeconds is { } delay)
            experience = experience with { AutoNextSeconds = delay };
        var sessions = received.Sessions is null ? current.Sessions :
            MergeSessions(current.Sessions, received.Sessions);
        var follows = received.SeriesFollows ?? current.SeriesFollows;
        if (received.SeriesFollows is { } confirmedFollows && pending.SeriesFollows is { Length: > 0 } updates)
        {
            var byId = confirmedFollows.ToDictionary(item => item.TmdbId);
            foreach (var update in updates) byId[update.TmdbId] = update;
            follows = [.. byId.Values];
        }
        return received with
        {
            List = [.. list], Progress = [.. progress.Values], Favorites = favorites, Collections = collections,
            PreferredLanguage = language, ProfileDetails = details, Experience = experience, Sessions = sessions, SeriesFollows = follows,
            Avatar = sent.Avatar == current.Avatar ? received.Avatar ?? current.Avatar : current.Avatar
        };
    }

    private static SyncSeriesFollow[]? FollowChanges(SyncSeriesFollow[]? baseline, SyncSeriesFollow[]? current)
    {
        if (current is null) return null;
        var known = baseline?.ToDictionary(item => item.TmdbId) ?? [];
        return [.. current.Where(item => known.GetValueOrDefault(item.TmdbId) != item)];
    }

    internal static bool ValidFollows(SyncSeriesFollow[]? items) =>
        items is null || items.Length <= 12000 && items.All(item => item is { TmdbId: > 0 }) &&
        items.Select(item => item.TmdbId).Distinct().Count() == items.Length;

    internal static LibrarySyncRequest LimitSessionExchange(LibrarySyncRequest request, LibrarySyncSnapshot? baseline) =>
        request with
        {
            Sessions = request.Sessions?.OrderBy(item => item.Id, StringComparer.Ordinal).Take(SessionPageSize).ToArray(),
            SessionCursor = new(baseline?.SessionPage?.NextAfter)
        };

    internal static LibrarySyncSnapshot ConfirmSessionPage(LibrarySyncSnapshot received, LibrarySyncSnapshot? baseline)
    {
        if (received.SessionPage is not { } page) return received;
        return received with
        {
            Sessions = MergeSessions(baseline?.Sessions, (received.Sessions ?? []).Concat(page.Acknowledged)),
            SessionPage = new(page.NextAfter, [])
        };
    }

    private static SyncPlaybackSession[] MergeSessions(SyncPlaybackSession[]? existing, IEnumerable<SyncPlaybackSession> incoming)
    {
        var sessions = existing?.ToDictionary(item => item.Id) ?? [];
        foreach (var item in incoming)
            sessions[item.Id] = sessions.TryGetValue(item.Id, out var previous) ? previous.Merge(item) : item;
        return [.. sessions.Values];
    }

    private static SyncPlaybackSession[]? SessionChanges(SyncPlaybackSession[]? baseline, SyncPlaybackSession[]? current)
    {
        if (current is null) return null;
        var known = baseline?.ToDictionary(item => item.Id) ?? [];
        return [.. current.Where(item => !known.TryGetValue(item.Id, out var previous) || previous != item)];
    }

    internal static bool ValidSessions(SyncPlaybackSession[]? sessions) =>
        sessions is null || sessions.Length <= 12000 && sessions.All(item => item is { Valid: true }) &&
        sessions.Select(item => item.Id).Distinct().Count() == sessions.Length;

    private static SyncPlaybackLanguageChange? LanguageChange(LibrarySyncSnapshot? baseline, LibrarySyncSnapshot current)
    {
        if (!current.SupportsPlaybackLanguageChanges) return null;
        if (baseline?.SupportsPlaybackLanguageChanges != true && current.PreferredLanguage is null) return null;
        var change = new SyncPlaybackLanguageChange(baseline?.PreferredLanguage, current.PreferredLanguage);
        return change.Valid ? change : null;
    }

    private static SyncCollectionChange[]? CollectionChanges(SyncCollection[]? baseline, SyncCollection[]? current)
    {
        if (current is null) return null;
        var before = baseline?.ToDictionary(item => item.Id) ?? [];
        var after = current.ToDictionary(item => item.Id);
        return [.. before.Keys.Union(after.Keys)
            .Select(id => new SyncCollectionChange(id, before.GetValueOrDefault(id), after.GetValueOrDefault(id)))
            .Where(change => !SameCollection(change.Before, change.After))];
    }

    internal static bool SameCollection(SyncCollection? first, SyncCollection? second) =>
        first == second || first is not null && second is not null &&
        first.Id == second.Id && first.Name == second.Name && first.Description == second.Description &&
        first.Items.SequenceEqual(second.Items);

    internal static SyncCollection? ResolveCollection(SyncCollection? current, SyncCollectionChange change)
    {
        if (SameCollection(change.Before, change.After)) return current;
        if (change.After is not { } incoming) return null;
        if (SameCollection(current, change.Before)) return incoming;
        if (current is null || change.Before is not { } before) return current;

        var removed = before.Items.Except(incoming.Items).ToHashSet();
        var items = current.Items.Where(item => !removed.Contains(item)).Union(incoming.Items.Except(before.Items)).ToArray();
        if (items.Length > 300) throw new LibrarySyncCollectionLimitException();
        return current with
        {
            Name = before.Name == incoming.Name ? current.Name : incoming.Name,
            Description = before.Description == incoming.Description ? current.Description : incoming.Description,
            Items = items
        };
    }

    private static SyncListChange[] MembershipChanges(SyncTitle[]? baseline, SyncTitle[] current)
    {
        var before = baseline?.ToHashSet() ?? [];
        var after = current.ToHashSet();
        return [.. before.Union(after).Where(title => before.Contains(title) != after.Contains(title))
            .Select(title => new SyncListChange(title, after.Contains(title)))];
    }

    public static bool SamePosition(SyncPosition? first, SyncPosition? second) =>
        first == second || first is not null && second is not null &&
        (first with { UpdatedAt = second.UpdatedAt }) == second;

    public static SyncPosition? Resolve(SyncPosition? current, SyncPosition? before, SyncPosition? incoming)
    {
        var barrier = current?.ResetAt;
        if (incoming?.ResetAt is { } remoteReset && (barrier is null || remoteReset > barrier))
            return incoming;
        if (barrier is not null && incoming is not null && !IsReset(incoming) &&
            (incoming.ResetAt ?? before?.ResetAt) != barrier &&
            (incoming.ResetAt is null || incoming.ResetAt < barrier)) return current;
        var result = ResolvePosition(current, before, incoming);
        if (result is null || barrier is null || result.ResetAt >= barrier) return result;
        return result with { ResetAt = barrier, UpdatedAt = result.UpdatedAt < barrier ? barrier.Value : result.UpdatedAt };
    }

    private static SyncPosition? ResolvePosition(SyncPosition? current, SyncPosition? before, SyncPosition? incoming)
    {
        if (SamePosition(before, incoming)) return current;
        if (SamePosition(current, before)) return incoming;
        if (incoming is null) return current;
        if (current is null) return before is null ? incoming : null;
        if (IsReset(current)) return IsReset(incoming) && incoming.UpdatedAt > current.UpdatedAt ? incoming : current;
        if (IsReset(incoming) && before is not null && !IsReset(before)) return incoming;
        if (current.Watched && !incoming.Watched)
            return before?.Watched == true && incoming.UpdatedAt >= current.UpdatedAt ? incoming : current;
        if (!current.Watched && incoming.Watched && current.Percent > 0) return incoming;
        return incoming.UpdatedAt > current.UpdatedAt ? incoming : current;
    }

    private static bool IsReset(SyncPosition position) =>
        !position.Watched && position.Percent == 0 && position.Seconds is null or 0;
}
