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
    double? DurationSeconds = null, bool HiddenFromContinue = false);
public sealed record LocalCollection(string Name, string? Description, List<LocalTitle> Items);
public sealed record LocalProviderChoice(string Id, bool Enabled = true);
public sealed record LocalPlaybackPreference(string? ProviderId = null, string? Language = null,
    string? SubtitleLanguage = null, double Offset = 0);
public sealed record LocalExperience(string? Audio = null, string? Subtitles = null, bool Television = false,
    List<JsonElement>? Sections = null, bool SkipSegments = true);
public sealed record LocalStatistics(int Sessions = 0, double EffectiveSeconds = 0, int Completed = 0);

public sealed class LocalData
{
    public int ProfileId { get; set; } = 1;
    public List<LocalProfile> Profiles { get; set; } = [new(1, "Perfil")];
    public Dictionary<int, List<LocalTitle>> Lists { get; set; } = [];
    public Dictionary<int, List<LocalPlayback>> History { get; set; } = [];
    public Dictionary<int, HashSet<string>> ExtraProviders { get; set; } = [];
    public Dictionary<int, List<LocalTitle>> Favorites { get; set; } = [];
    public Dictionary<int, List<LocalCollection>> Collections { get; set; } = [];
    public Dictionary<int, List<LocalProviderChoice>> Providers { get; set; } = [];
    public Dictionary<int, string> PreferredProviders { get; set; } = [];
    public Dictionary<int, LocalExperience> Experience { get; set; } = [];
    public Dictionary<string, LocalPlaybackPreference> PlaybackPreferences { get; set; } = [];
    public Dictionary<int, LocalStatistics> Statistics { get; set; } = [];
    public Dictionary<string, JsonElement> PreviousPreferences { get; set; } = [];
    public Dictionary<string, JsonElement> Snapshot { get; set; } = [];
    public Dictionary<int, LibrarySyncSnapshot> SyncBaseline { get; set; } = [];
    public Dictionary<int, List<string>> Searches { get; set; } = [];
    public Dictionary<int, bool> AutoNext { get; set; } = [];
    public HashSet<int> ReducedMotion { get; set; } = [];
}

public sealed class LocalState(string directory)
{
    private readonly SemaphoreSlim gate = new(1);
    private string PathToFile => Path.Combine(directory, "streamhub-mobile.json");
    public bool Exists => File.Exists(PathToFile);
    public LocalData Data { get; private set; } = new();
    public LocalProfile Profile => Data.Profiles.First(profile => profile.Id == Data.ProfileId);
    public IReadOnlyList<LocalTitle> List => Data.Lists.GetValueOrDefault(Profile.Id) ?? [];
    public IReadOnlyList<LocalPlayback> Recent => Data.History.GetValueOrDefault(Profile.Id) ?? [];
    public IReadOnlyList<LocalTitle> Favorites => Data.Favorites.GetValueOrDefault(Profile.Id) ?? [];
    public IReadOnlyList<LocalCollection> Collections => Data.Collections.GetValueOrDefault(Profile.Id) ?? [];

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
        await using var file = File.OpenRead(PathToFile);
        Data = await JsonSerializer.DeserializeAsync<LocalData>(file, Json) ?? new();
        if (Data.Profiles.Count == 0) Data.Profiles.Add(new(1, "Perfil"));
        if (!Data.Profiles.Any(profile => profile.Id == Data.ProfileId)) Data.ProfileId = Data.Profiles[0].Id;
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
            await SaveAsync(imported);
            Data = imported;
        }
        finally { gate.Release(); }
    }

    public async Task ChangeAsync(Action<LocalData> edit)
    {
        await gate.WaitAsync();
        try
        {
            edit(Data);
            await SaveAsync(Data);
        }
        finally { gate.Release(); }
    }

    private async Task SaveAsync(LocalData data)
    {
        Directory.CreateDirectory(directory);
        var pending = PathToFile + ".writing";
        await using (var file = File.Create(pending))
            await JsonSerializer.SerializeAsync(file, data, Json);
        File.Move(pending, PathToFile, overwrite: true);
    }

    public Task ToggleAsync(LocalTitle title)
    {
        var id = Profile.Id;
        return ChangeAsync(data =>
        {
            if (!data.Lists.TryGetValue(id, out var list)) data.Lists[id] = list = [];
            if (list.RemoveAll(item => item.Type == title.Type && item.Id == title.Id) == 0) list.Insert(0, title);
        });
    }

    public Task SetProfilePhotoAsync(int profile, string? photo) => ChangeAsync(data =>
    {
        var index = data.Profiles.FindIndex(item => item.Id == profile);
        if (index >= 0)
            data.Profiles[index] = data.Profiles[index] with { Avatar = photo };
    });

    public Task RecordAsync(int profile, LocalPlayback position) => ChangeAsync(data =>
    {
        if (!data.History.TryGetValue(profile, out var list)) data.History[profile] = list = [];
        var existing = list.FirstOrDefault(item => item.Title.Type == position.Title.Type && item.Title.Id == position.Title.Id &&
            item.Season == position.Season && item.Episode == position.Episode);
        if (existing is { Percent: >= 100 } && position.Percent < 100) return;
        list.RemoveAll(item => item.Title.Type == position.Title.Type && item.Title.Id == position.Title.Id &&
            item.Season == position.Season && item.Episode == position.Episode);
        list.Insert(0, position with { HiddenFromContinue = existing?.HiddenFromContinue ?? position.HiddenFromContinue });
    });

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
