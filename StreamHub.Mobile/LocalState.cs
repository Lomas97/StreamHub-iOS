using System.Text.Json;
using StreamHub.Models;

namespace StreamHub.Mobile;

public interface IDeviceSecrets
{
    Task<string?> ReadAsync(string key);
    Task WriteAsync(string key, string value);
}

public sealed record LocalProfile(int Id, string Name, string Language = "es-ES", string Region = "ES");
public sealed record LocalTitle(string Type, int Id, string Name, string? Poster)
{
    public static LocalTitle From(MediaSummary item, string fallback) => new(
        item.MediaType is "movie" or "tv" ? item.MediaType : fallback,
        item.Id, item.DisplayTitle, item.PosterPath);
}
public sealed record LocalPlayback(LocalTitle Title, int? Season, int? Episode, double Seconds, double Percent, DateTimeOffset Date);

public sealed class LocalData
{
    public int ProfileId { get; set; } = 1;
    public List<LocalProfile> Profiles { get; set; } = [new(1, "Perfil")];
    public Dictionary<int, List<LocalTitle>> Lists { get; set; } = [];
    public Dictionary<int, List<LocalPlayback>> History { get; set; } = [];
    public Dictionary<int, HashSet<string>> ExtraProviders { get; set; } = [];
}

public sealed class LocalState(string directory)
{
    private readonly SemaphoreSlim gate = new(1);
    private string PathToFile => Path.Combine(directory, "streamhub-mobile.json");
    public LocalData Data { get; private set; } = new();
    public LocalProfile Profile => Data.Profiles.First(profile => profile.Id == Data.ProfileId);
    public IReadOnlyList<LocalTitle> List => Data.Lists.GetValueOrDefault(Profile.Id) ?? [];
    public IReadOnlyList<LocalPlayback> Recent => Data.History.GetValueOrDefault(Profile.Id) ?? [];

    public async Task LoadAsync()
    {
        if (!File.Exists(PathToFile)) return;
        await using var file = File.OpenRead(PathToFile);
        Data = await JsonSerializer.DeserializeAsync<LocalData>(file) ?? new();
        if (Data.Profiles.Count == 0) Data.Profiles.Add(new(1, "Perfil"));
        if (!Data.Profiles.Any(profile => profile.Id == Data.ProfileId)) Data.ProfileId = Data.Profiles[0].Id;
    }

    public async Task ChangeAsync(Action<LocalData> edit)
    {
        await gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(directory);
            edit(Data);
            var pending = PathToFile + ".writing";
            await using (var file = File.Create(pending))
                await JsonSerializer.SerializeAsync(file, Data);
            File.Move(pending, PathToFile, overwrite: true);
        }
        finally { gate.Release(); }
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

    public Task RecordAsync(int profile, LocalPlayback position) => ChangeAsync(data =>
    {
        if (!data.History.TryGetValue(profile, out var list)) data.History[profile] = list = [];
        list.RemoveAll(item => item.Title.Type == position.Title.Type && item.Title.Id == position.Title.Id &&
            item.Season == position.Season && item.Episode == position.Episode);
        list.Insert(0, position);
        if (list.Count > 200) list.RemoveAt(200);
    });
}
