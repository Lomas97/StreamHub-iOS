using System.Text.Json.Serialization;

namespace StreamHub.Services;

public sealed record SyncTitle(string Type, int TmdbId)
{
    [JsonIgnore] public bool Valid => Type is "movie" or "tv" && TmdbId > 0;
}

public sealed record SyncPosition(SyncTitle Title, int Season, int Episode, bool Watched, double Percent,
    double? Seconds, double? Duration, bool Hidden, DateTimeOffset UpdatedAt)
{
    [JsonIgnore] public bool Valid => Title is { Valid: true } && (Title.Type == "movie" ? Season == 0 && Episode == 0 : Season >= 0 && Episode > 0)
        && double.IsFinite(Percent) && Percent is >= 0 and <= 100
        && (Seconds is null || double.IsFinite(Seconds.Value) && Seconds >= 0)
        && (Duration is null || double.IsFinite(Duration.Value) && Duration > 0)
        && (Seconds is null || Duration is null || Seconds <= Duration);
    [JsonIgnore] public (SyncTitle Title, int Season, int Episode) Key => (Title, Season, Episode);
}

public sealed record SyncListChange(SyncTitle Title, bool Present);
public sealed record SyncProgressChange(SyncTitle Title, int Season, int Episode, SyncPosition? Before, SyncPosition? After)
{
    [JsonIgnore] public (SyncTitle Title, int Season, int Episode) Key => (Title, Season, Episode);
}

public sealed record LibrarySyncRequest(SyncListChange[] List, SyncProgressChange[] Progress);
public sealed record LibrarySyncSnapshot(string Profile, SyncTitle[] List, SyncPosition[] Progress, string? PreferredLanguage);

public static class LibrarySyncRules
{
    public static bool SamePosition(SyncPosition? first, SyncPosition? second) =>
        first == second || first is not null && second is not null &&
        (first with { UpdatedAt = second.UpdatedAt }) == second;

    public static SyncPosition? Resolve(SyncPosition? current, SyncPosition? before, SyncPosition? incoming)
    {
        if (SamePosition(before, incoming)) return current;
        if (SamePosition(current, before)) return incoming;
        if (incoming is null) return current;
        if (current is null) return before is null ? incoming : null;
        if (current.Watched && !incoming.Watched)
            return before?.Watched == true && incoming.UpdatedAt >= current.UpdatedAt ? incoming : current;
        if (!current.Watched && incoming.Watched && current.Percent > 0) return incoming;
        return incoming.UpdatedAt > current.UpdatedAt ? incoming : current;
    }
}
