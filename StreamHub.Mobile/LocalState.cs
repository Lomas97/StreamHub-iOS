using System.Text.Json;
using StreamHub.Models;
using StreamHub.Services;

namespace StreamHub.Mobile;

public interface IDeviceSecrets
{
    Task<string?> ReadAsync(string key);
    Task WriteAsync(string key, string value);
}

public sealed record LocalProfile(int Id, string Name, string Language = "es-ES", string Region = "ES",
    string? AvatarKey = null, string? Avatar = null, bool KidProfile = false, string? PreferredPlaybackLanguage = null);
public sealed record LocalTitle(string Type, int Id, string Name, string? Poster,
    string? Backdrop = null, string? Year = null, double Rating = 0)
{
    public static LocalTitle From(MediaSummary item, string fallback) => new(
        item.MediaType is "movie" or "tv" or "person" ? item.MediaType : fallback,
        item.Id, item.DisplayTitle, item.MediaType == "person" ? item.ProfilePath : item.PosterPath,
        item.BackdropPath, item.DisplayDate is { Length: >= 4 } date ? date[..4] : null, item.VoteAverage);
}
public sealed record LocalPlayback(LocalTitle Title, int? Season, int? Episode, double Seconds, double Percent, DateTimeOffset Date,
    double? DurationSeconds = null, bool HiddenFromContinue = false, DateTimeOffset? ResetAt = null)
{
    internal DateTimeOffset? LastReset => ResetAt ?? (Percent == 0 && Seconds == 0 ? Date : null);
}
public sealed record LocalCollection(string Name, string? Description, List<LocalTitle> Items, string? SyncId = null);
/// <summary>Plataforma elegida para Inicio, en el orden del perfil.</summary>
public sealed record LocalHomePlatform(string Key, int ProviderId, string Name, string? Logo);
public sealed record LocalProviderChoice(string Id, bool Enabled = true);
public sealed record LocalPlaybackPreference(string? ProviderId = null, string? Language = null,
    string? SubtitleLanguage = null, double Offset = 0);
internal static class MobilePlaybackOrder
{
    internal const string InPlayer = "server";

    internal static string Audio(string? profileAudio, string? lastAudio, string? experienceAudio, string? originalLanguage) =>
        new[] { profileAudio, lastAudio, experienceAudio }.FirstOrDefault(PlaybackLanguage.IsPreference) ??
        PlaybackLanguage.Default(originalLanguage);

    internal static string Group(PlaybackSource item)
    {
        if (!PlaybackLanguage.HasVersionAudio(item)) return InPlayer;
        if (PlaybackLanguage.IsPreference(item.LanguageCode)) return item.LanguageCode!;
        return HDFullPlaybackSelection.Classify(item.Audio, item.Subtitles) switch
        {
            "castellano" => "es-ES", "latino" => "es-MX", "vose" => "en-US", _ => InPlayer
        };
    }

    internal static PlaybackSource[] Sort(IEnumerable<PlaybackSource> sources, string audio, string? preferredProvider, string? lastProvider) =>
        sources.Select(source => (Source: source, Language: Group(source)))
            .OrderBy(item => Priority(item.Source.SourceId, item.Language, audio, preferredProvider))
            .ThenByDescending(item => lastProvider is not null && item.Source.SourceId == lastProvider)
            .Select(item => item.Source).ToArray();

    private static int Priority(string? provider, string language, string audio, string? preferredProvider)
    {
        if (preferredProvider is not null && provider == preferredProvider &&
            (language == audio || language == InPlayer)) return 0;
        if (language == audio) return 1;
        return language == InPlayer ? 2 : 3;
    }
}

public sealed record LocalExperience(string? Audio = null, string? Subtitles = null, bool Television = false,
    List<JsonElement>? Sections = null, bool SkipSegments = true, int? AutoNextSeconds = null);
public sealed record LocalStatistics(int Sessions = 0, double EffectiveSeconds = 0, int Completed = 0);
public sealed record LocalSyncName(string LocalName, bool KeepLocalName);
public sealed record LocalSyncTarget(string Profile, string Fingerprint);

public sealed class LocalData
{
    public HashSet<int> HideSeenProfiles { get; set; } = [];
    public int ProfileId { get; set; } = 1;
    public List<LocalProfile> Profiles { get; set; } = [new(1, "Perfil")];
    public Dictionary<int, List<LocalTitle>> Lists { get; set; } = [];
    public Dictionary<int, List<LocalPlayback>> History { get; set; } = [];
    public Dictionary<int, HashSet<string>> ExtraProviders { get; set; } = [];
    public Dictionary<int, List<LocalTitle>> Favorites { get; set; } = [];
    public Dictionary<int, Dictionary<int, bool>> SeriesFollows { get; set; } = [];
    public Dictionary<int, List<LocalCollection>> Collections { get; set; } = [];
    public Dictionary<int, List<LocalProviderChoice>> Providers { get; set; } = [];
    public Dictionary<int, string> PreferredProviders { get; set; } = [];
    public Dictionary<int, LocalExperience> Experience { get; set; } = [];
    public Dictionary<string, LocalPlaybackPreference> PlaybackPreferences { get; set; } = [];
    public Dictionary<int, LocalStatistics> Statistics { get; set; } = [];
    public Dictionary<int, Dictionary<string, SyncPlaybackSession>> PlaybackSessions { get; set; } = [];
    public bool PlaybackSessionsImported { get; set; }
    public Dictionary<string, JsonElement> PreviousPreferences { get; set; } = [];
    public Dictionary<string, JsonElement> Snapshot { get; set; } = [];
    public Dictionary<int, LibrarySyncSnapshot> SyncBaseline { get; set; } = [];
    public Dictionary<int, LocalSyncName> SyncNames { get; set; } = [];
    public Dictionary<int, LocalSyncTarget?> PendingSyncTargets { get; set; } = [];
    public Dictionary<int, List<string>> Searches { get; set; } = [];
    public Dictionary<int, bool> AutoNext { get; set; } = [];
    public HashSet<int> ReducedMotion { get; set; } = [];
    public Dictionary<int, List<LocalHomePlatform>> HomePlatforms { get; set; } = [];
}

public sealed class LocalState(string directory)
{
    private readonly SemaphoreSlim gate = new(1);
    private string PathToFile => Path.Combine(directory, "streamhub-mobile.json");
    public bool Exists => File.Exists(PathToFile);
    public LocalData Data { get; private set; } = new();
    public LocalProfile Profile => Data.Profiles.First(profile => profile.Id == Data.ProfileId);
    internal bool IsSubtitleServiceAllowed(string id) =>
        Data.Providers.GetValueOrDefault(Profile.Id)?.FirstOrDefault(choice => choice.Id == id)?.Enabled ?? true;

    internal Task SetSubtitleServiceAsync(string id, bool enabled)
    {
        var profile = Profile.Id;
        return ChangeAsync(data =>
        {
            if (!data.Profiles.Any(item => item.Id == profile)) return;
            if (!data.Providers.TryGetValue(profile, out var choices))
                data.Providers[profile] = choices = [];
            choices.RemoveAll(choice => choice.Id == id);
            choices.Add(new(id, enabled));
        });
    }

    public IReadOnlyList<LocalTitle> List => Data.Lists.GetValueOrDefault(Profile.Id) ?? [];
    public IReadOnlyList<LocalPlayback> Recent => Data.History.GetValueOrDefault(Profile.Id)?
        .Where(item => item.Percent > 0 || item.Seconds > 0).ToArray() ?? [];
    public IReadOnlyList<LocalTitle> Favorites => Data.Favorites.GetValueOrDefault(Profile.Id) ?? [];
    internal IEnumerable<int> FollowedSeries()
    {
        var choices = Data.SeriesFollows.GetValueOrDefault(Profile.Id) ?? [];
        return choices.Where(item => item.Value).Select(item => item.Key)
            .Concat(Recent.Select(item => item.Title).Concat(List).Where(item => item.Type == "tv").Select(item => item.Id))
            .Where(id => choices.GetValueOrDefault(id, true)).Distinct();
    }

    internal Task SetSeriesFollowAsync(int id, bool following)
    {
        var profile = Profile.Id;
        return ChangeAsync(data =>
        {
            if (!data.SeriesFollows.TryGetValue(profile, out var choices)) data.SeriesFollows[profile] = choices = [];
            choices[id] = following;
        });
    }
    public IReadOnlyList<LocalCollection> Collections => Data.Collections.GetValueOrDefault(Profile.Id) ?? [];
    internal int? AutoNextPreference(int profile) =>
        Data.Experience.GetValueOrDefault(profile)?.AutoNextSeconds ??
        (Data.AutoNext.TryGetValue(profile, out var enabled) ? enabled ? 5 : 0 : null);

    public LocalStatistics ProfileStatistics
    {
        get
        {
            var imported = Data.Statistics.GetValueOrDefault(Profile.Id) ?? new();
            if (!Data.PlaybackSessions.TryGetValue(Profile.Id, out var sessions)) return imported;
            var visible = sessions.Values.Where(item => !item.Deleted).ToArray();
            return new(imported.Sessions + visible.Length, imported.EffectiveSeconds + visible.Sum(item => item.EffectiveSeconds),
                imported.Completed + visible.Count(item => item.Completed));
        }
    }

    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    internal async Task<T> ReadAsync<T>(Func<LocalData, T> read, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { return read(Data); }
        finally { gate.Release(); }
    }

    public async Task LoadAsync()
    {
        if (!File.Exists(PathToFile)) return;
        await gate.WaitAsync();
        try
        {
            LocalData loaded;
            await using (var file = File.OpenRead(PathToFile))
                loaded = await JsonSerializer.DeserializeAsync<LocalData>(file, Json) ?? new();
            if (loaded.Profiles.Count == 0) loaded.Profiles.Add(new(1, "Perfil"));
            if (!loaded.Profiles.Any(profile => profile.Id == loaded.ProfileId)) loaded.ProfileId = loaded.Profiles[0].Id;
            if (EnsureCollectionIdentities(loaded) | ImportPlaybackSessions(loaded)) await SaveAsync(loaded);
            Data = loaded;
        }
        finally { gate.Release(); }
    }

    public async Task ImportAsync(LocalData imported)
    {
        await gate.WaitAsync();
        try
        {
            if (Exists) return;
            if (imported.Profiles.Count == 0 || imported.Profiles.Any(profile => profile.Id <= 0) ||
                imported.Profiles.Select(profile => profile.Id).Distinct().Count() != imported.Profiles.Count ||
                imported.Profiles.All(profile => profile.Id != imported.ProfileId))
                throw new InvalidDataException("La copia personal no contiene perfiles válidos.");
            EnsureCollectionIdentities(imported);
            ImportPlaybackSessions(imported);
            await SaveAsync(imported);
            Data = imported;
        }
        finally { gate.Release(); }
    }

    internal SemaphoreSlim LocalChange { get; } = new(0, 1);

    public Task ChangeAsync(Action<LocalData> edit) => ChangeAsync(edit, null);

    internal async Task<bool> ApplySyncAsync(int profile, Action<LocalData> edit, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (Data.Profiles.All(item => item.Id != profile)) return false;
            var staged = JsonSerializer.SerializeToElement(Data, Json).Deserialize<LocalData>(Json)
                ?? throw new InvalidDataException("No se pudo preparar el estado de sincronización.");
            edit(staged);
            EnsureCollectionIdentities(staged);
            ct.ThrowIfCancellationRequested();
            await SaveAsync(staged);
            Data = staged;
            return true;
        }
        finally { gate.Release(); }
    }

    private async Task ChangeAsync(Action<LocalData> edit, Func<LocalData, Action>? captureRollback)
    {
        await gate.WaitAsync();
        try
        {
            var rollback = captureRollback?.Invoke(Data);
            try
            {
                edit(Data);
                EnsureCollectionIdentities(Data);
                await SaveAsync(Data);
                if (LocalChange.CurrentCount == 0) LocalChange.Release();
            }
            catch
            {
                rollback?.Invoke();
                throw;
            }
        }
        finally { gate.Release(); }
    }

    private static bool EnsureCollectionIdentities(LocalData data)
    {
        var changed = false;
        foreach (var collections in data.Collections.Values)
        {
            var ids = new HashSet<Guid>();
            for (var index = 0; index < collections.Count; index++)
            {
                var collection = collections[index];
                if (!Guid.TryParseExact(collection.SyncId, "N", out var id) || id == Guid.Empty || !ids.Add(id))
                {
                    id = Guid.NewGuid();
                    ids.Add(id);
                }
                var canonical = id.ToString("N");
                if (canonical == collection.SyncId) continue;
                collections[index] = collection with { SyncId = canonical };
                changed = true;
            }
        }
        return changed;
    }

    private sealed record ImportedSession(string Id, int ProfileId, string MediaType, int TmdbId, int SeasonNumber,
        int EpisodeNumber, string StartedAt, string LastActivity, double EffectiveSeconds, int Completed, int Deleted);

    private static bool ImportPlaybackSessions(LocalData data)
    {
        if (data.PlaybackSessionsImported || !data.Snapshot.TryGetValue("playbackSessions", out var rows) ||
            rows.ValueKind != JsonValueKind.Array) return false;
        var known = data.Profiles.Select(profile => profile.Id).ToHashSet();
        foreach (var row in rows.EnumerateArray())
        {
            ImportedSession? imported;
            try { imported = row.Deserialize<ImportedSession>(Json); }
            catch (JsonException) { continue; }
            if (imported is null || !known.Contains(imported.ProfileId) ||
                !DateTimeOffset.TryParse(imported.StartedAt, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var started) ||
                !DateTimeOffset.TryParse(imported.LastActivity, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var activity)) continue;
            var item = new SyncPlaybackSession(imported.Id, new(imported.MediaType, imported.TmdbId),
                imported.SeasonNumber, imported.EpisodeNumber, started, activity,
                imported.EffectiveSeconds, imported.Completed != 0, imported.Deleted != 0);
            if (!item.Valid) continue;
            if (!data.PlaybackSessions.TryGetValue(imported.ProfileId, out var sessions))
                data.PlaybackSessions[imported.ProfileId] = sessions = [];
            if (!sessions.TryAdd(item.Id, item) || item.Deleted ||
                !data.Statistics.TryGetValue(imported.ProfileId, out var totals)) continue;
            data.Statistics[imported.ProfileId] = new(Math.Max(0, totals.Sessions - 1),
                Math.Max(0, totals.EffectiveSeconds - item.EffectiveSeconds), Math.Max(0, totals.Completed - (item.Completed ? 1 : 0)));
        }
        data.PlaybackSessionsImported = true;
        return true;
    }

    private async Task SaveAsync(LocalData data)
    {
        Directory.CreateDirectory(directory);
        var pending = $"{PathToFile}.{Guid.NewGuid():N}.writing";
        try
        {
            await using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await JsonSerializer.SerializeAsync(file, data, Json);
            File.Move(pending, PathToFile, overwrite: true);
        }
        finally
        {
            try { File.Delete(pending); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public Task ToggleAsync(LocalTitle title) => ToggleTitleAsync(title, data => data.Lists);

    public Task ToggleFavoriteAsync(LocalTitle title) => ToggleTitleAsync(title, data => data.Favorites);

    private Task ToggleTitleAsync(LocalTitle title, Func<LocalData, Dictionary<int, List<LocalTitle>>> select)
    {
        var id = Profile.Id;
        return ChangeAsync(data =>
        {
            var titles = select(data);
            var list = titles.GetValueOrDefault(id)?.ToList() ?? [];
            if (list.RemoveAll(item => item.Type == title.Type && item.Id == title.Id) == 0) list.Insert(0, title);
            titles[id] = list;
        }, data =>
        {
            var titles = select(data);
            var previous = titles.GetValueOrDefault(id);
            return () =>
            {
                if (previous is null) titles.Remove(id);
                else titles[id] = previous;
            };
        });
    }

    public Task SetProfilePhotoAsync(int profile, string? photo) => ChangeAsync(data =>
    {
        var index = data.Profiles.FindIndex(item => item.Id == profile);
        if (index >= 0)
            data.Profiles[index] = data.Profiles[index] with { Avatar = photo };
    });

    private static Action CapturePlaybackRollback(LocalData data, int profile, string? playbackSession)
    {
        var history = data.History.GetValueOrDefault(profile)?.ToList();
        var sessions = data.PlaybackSessions.GetValueOrDefault(profile);
        var previous = playbackSession is null ? null : sessions?.GetValueOrDefault(playbackSession);
        return () =>
        {
            if (history is null) data.History.Remove(profile);
            else data.History[profile] = history;
            if (sessions is null) data.PlaybackSessions.Remove(profile);
            else if (playbackSession is not null)
            {
                if (previous is null) sessions.Remove(playbackSession);
                else sessions[playbackSession] = previous;
            }
        };
    }

    public Task RecordAsync(int profile, LocalPlayback position, DateTimeOffset sessionStartedAt,
        string? playbackSession = null, double effectiveSeconds = 0) => ChangeAsync(data =>
    {
        if (data.Profiles.All(item => item.Id != profile)) return;
        if (!data.History.TryGetValue(profile, out var list)) data.History[profile] = list = [];
        var existing = list.FirstOrDefault(item => item.Title.Type == position.Title.Type && item.Title.Id == position.Title.Id &&
            item.Season == position.Season && item.Episode == position.Episode);
        if (existing?.LastReset >= sessionStartedAt) return;
        if (Guid.TryParseExact(playbackSession, "N", out _) && double.IsFinite(effectiveSeconds) &&
            effectiveSeconds is >= 0 and <= 86_400)
        {
            if (!data.PlaybackSessions.TryGetValue(profile, out var sessions))
                data.PlaybackSessions[profile] = sessions = [];
            var previous = sessions.GetValueOrDefault(playbackSession!);
            var sample = new SyncPlaybackSession(playbackSession!, new(position.Title.Type, position.Title.Id),
                position.Season ?? 0, position.Episode ?? 0, sessionStartedAt, position.Date,
                effectiveSeconds, position.Percent >= 100);
            if (sample.Valid) sessions[playbackSession!] = previous?.Merge(sample) ?? sample;
        }
        if (existing is { Percent: >= 100 } && position.Percent < 100) return;
        list.RemoveAll(item => item.Title.Type == position.Title.Type && item.Title.Id == position.Title.Id &&
            item.Season == position.Season && item.Episode == position.Episode);
        list.Insert(0, position with { HiddenFromContinue = existing?.HiddenFromContinue ?? position.HiddenFromContinue, ResetAt = existing?.LastReset });
    }, data => CapturePlaybackRollback(data, profile, playbackSession));

    public Task HideFromContinueAsync(LocalTitle title)
    {
        var id = Profile.Id;
        return ChangeAsync(data =>
        {
            if (!data.History.TryGetValue(id, out var history)) return;
            for (var i = 0; i < history.Count; i++)
            {
                var item = history[i];
                if (item.Title.Type == title.Type && item.Title.Id == title.Id && item.Percent < 100 && (item.Percent > 0 || item.Seconds > 0) &&
                    !item.HiddenFromContinue)
                    history[i] = item with { HiddenFromContinue = true, Date = DateTimeOffset.UtcNow };
            }
        });
    }
}
