using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StreamHub.Models;
using StreamHub.Services;

namespace StreamHub.Mobile;

public sealed partial class Main
{
    private string view = "home", heading = "Inicio", search = "", detailType = "movie";
    private string profileName = "", language = "es-ES", region = "ES";
    private string profilePlaybackLanguage = "en-US", syncAddress = "", syncPairing = "";
    private string? syncStatus;
    private CancellationTokenSource? syncLifetime;
    private string tmdb = "", subdl = "", openKey = "", openToken = "";
    private string preferredAudio = "en-US", preferredSubtitle = "es", seedKey = "";
    private double subtitleOffset;
    private bool importRequired, importing;
    private string? notice;
    private IReadOnlyList<LocalTitle> titles = [];
    private MediaDetail? detail;
    private RegionProviders? watchProviders;
    private IReadOnlyList<EpisodeSummary> episodes = [];
    private int season, episode;
    private SourceEpisode? playingEpisode;
    private PlaybackSource[] options = [];
    private PlaybackSource? source;
    private int sourceIndex;
    private IReadOnlyList<SubtitleCue> subtitles = [];
    private string session = "";
    private ElementReference player;
    private bool registerPlayer;
    private DotNetObjectReference<Main>? callback;
    private CancellationTokenSource? operation;
    private string SubtitleLookupLanguage => preferredSubtitle == "off" ? "es" : preferredSubtitle;
    private bool ShowContinue => State.Data.Experience.GetValueOrDefault(State.Profile.Id)?.Sections?.Any(item =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var id) && id.GetString() == "continue" &&
        item.TryGetProperty("visible", out var visible) && visible.ValueKind == JsonValueKind.False) != true;

    protected override async Task OnInitializedAsync()
    {
        try
        {
            await State.LoadAsync();
            if ((!State.Exists && Seed.Available) || await Seed.CredentialsPendingAsync(Secrets))
            {
                importRequired = true;
                return;
            }
            await InitializeCatalogAsync();
        }
        catch (Exception ex)
        {
            ShowSettings();
            notice = ex is IOException or JsonException ? "No se pudieron leer los datos guardados de StreamHub." :
                "No se pudieron leer las claves del iPhone.";
        }
    }

    private async Task InitializeCatalogAsync()
    {
        foreach (var key in MobileServices.Keys)
            Configuration[key] = await Secrets.ReadAsync(key);
        if (string.IsNullOrEmpty(Configuration[MobileServices.TmdbKey]))
        {
            ShowSettings();
            notice = "Introduce el token de lectura de TMDB para activar el catálogo.";
        }
        else await HomeAsync();
        syncLifetime ??= new CancellationTokenSource();
        _ = RunSyncAsync(syncLifetime.Token);
    }

    private async Task RunSyncAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(25));
        try
        {
            do { await InvokeAsync(() => SyncNowAsync(ct)); } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task SyncNowAsync(CancellationToken ct = default)
    {
        var id = State.Profile.Id;
        var result = await LibrarySync.SyncAsync(id, ct);
        if (result is null || ct.IsCancellationRequested || State.Profile.Id != id) return;
        if (result != syncStatus || view is "list" or "history" or "home")
        {
            syncStatus = result;
            StateHasChanged();
        }
    }

    private async Task ConnectSyncAsync()
    {
        try
        {
            await LibrarySync.ConfigureAsync(State.Profile.Id, syncAddress, syncPairing);
            syncPairing = "";
            await SyncNowAsync();
        }
        catch (ArgumentException ex) { syncStatus = ex.Message; }
        catch (Exception) { syncStatus = "No se pudo guardar el código en el llavero."; }
    }

    private async Task DisconnectSyncAsync()
    {
        await LibrarySync.DisconnectAsync(State.Profile.Id);
        syncAddress = syncPairing = "";
        syncStatus = "Vínculo borrado. La biblioteca permanece en este iPhone.";
    }

    private async Task ImportAsync()
    {
        if (importing) return;
        importing = true;
        try
        {
            if (!State.Exists && Seed.Available)
            {
                var imported = await Seed.ReadAsync(seedKey);
                await State.ImportAsync(imported);
            }
            await Seed.RestoreCredentialsAsync(seedKey, Secrets);
            importRequired = false;
            seedKey = "";
        }
        catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException)
        {
            notice = "La clave de la copia personal no es correcta.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            notice = "No se pudo validar o guardar la copia personal.";
        }
        catch (Exception)
        {
            notice = "El llavero no pudo completar la restauración. Vuelve a intentarlo.";
        }
        finally { importing = false; }
        if (importRequired) return;
        try { await InitializeCatalogAsync(); }
        catch (Exception)
        {
            ShowSettings();
            notice = "Se importó la copia. No se pudieron leer las claves del iPhone.";
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!registerPlayer || source is null) return;
        registerPlayer = false;
        callback ??= DotNetObjectReference.Create(this);
        await JS.InvokeVoidAsync("streamHubPlaybackProgress.register", player, callback);
    }

    private void Switch(string tab)
    {
        operation?.Cancel();
        view = tab;
        heading = tab switch { "list" => "Mi lista", "history" => "Historial", _ => "Inicio" };
        notice = null;
        ResetPlayer();
    }

    private CancellationToken Start()
    {
        operation?.Cancel();
        operation?.Dispose();
        operation = new CancellationTokenSource();
        return operation.Token;
    }

    private async Task OpenLibraryAsync(string tab)
    {
        Switch(tab);
        if (string.IsNullOrWhiteSpace(Configuration[MobileServices.TmdbKey])) return;
        var ct = Start();
        var profile = State.Profile;
        var pending = State.List.Concat(State.Favorites).Concat(State.Recent.Select(item => item.Title))
            .Concat(State.Collections.SelectMany(list => list.Items))
            .Where(title => title.Name.EndsWith($" #{title.Id}", StringComparison.Ordinal))
            .DistinctBy(title => (title.Type, title.Id)).ToArray();
        if (pending.Length == 0) return;
        var updated = new System.Collections.Concurrent.ConcurrentDictionary<(string, int), LocalTitle>();
        try
        {
            await Parallel.ForEachAsync(pending, new ParallelOptions
            {
                MaxDegreeOfParallelism = 4,
                CancellationToken = ct
            }, async (title, token) =>
            {
                try
                {
                    var detail = await Catalog.GetDetailAsync(title.Type, title.Id, profile.Language, token);
                    if (detail?.Id == title.Id) updated[(title.Type, title.Id)] = LocalTitle.From(detail, title.Type);
                }
                catch (TmdbException) { }
            });
            if (updated.IsEmpty || ct.IsCancellationRequested) return;
            LocalTitle Update(LocalTitle title) => updated.GetValueOrDefault((title.Type, title.Id), title);
            await State.ChangeAsync(data =>
            {
                if (data.Lists.TryGetValue(profile.Id, out var list)) data.Lists[profile.Id] = list.Select(Update).ToList();
                if (data.Favorites.TryGetValue(profile.Id, out var favorites)) data.Favorites[profile.Id] = favorites.Select(Update).ToList();
                if (data.History.TryGetValue(profile.Id, out var history))
                    data.History[profile.Id] = history.Select(item => item with { Title = Update(item.Title) }).ToList();
                if (data.Collections.TryGetValue(profile.Id, out var collections))
                    data.Collections[profile.Id] = collections.Select(list => list with { Items = list.Items.Select(Update).ToList() }).ToList();
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private void ResetPlayer()
    {
        source = null;
        options = [];
        subtitles = [];
        session = "";
    }

    private Task HomeAsync()
    {
        Switch("home");
        return BrowseAsync(async ct =>
        {
            var response = await Catalog.GetTrendingAsync("all", State.Profile.Language, ct);
            return response.Results.Where(item => item.MediaType is "movie" or "tv");
        }, null);
    }

    private Task ExploreAsync(string kind)
    {
        Switch("explore");
        heading = kind == "tv" ? "Series" : "Películas";
        return BrowseAsync(async ct => (await Catalog.DiscoverAsync(kind, State.Profile.Language, State.Profile.Region, ct: ct)).Results, kind);
    }

    private Task SearchAsync()
    {
        var text = search.Trim();
        if (text.Length == 0) return HomeAsync();
        Switch("search");
        heading = $"Resultados de {text}";
        return BrowseAsync(async ct => (await Catalog.SearchMultiAsync(text, State.Profile.Language, ct: ct)).Results, null);
    }

    private async Task BrowseAsync(Func<CancellationToken, Task<IEnumerable<MediaSummary>>> load, string? kind)
    {
        if (string.IsNullOrWhiteSpace(Configuration[MobileServices.TmdbKey]))
        {
            ShowSettings();
            notice = "Introduce el token de lectura de TMDB para activar el catálogo.";
            return;
        }
        var ct = Start();
        titles = [];
        notice = "Cargando catálogo…";
        try
        {
            var results = await load(ct);
            ct.ThrowIfCancellationRequested();
            titles = results.Where(item => !item.Adult && item.Id > 0 &&
                (kind is not null || item.MediaType is "movie" or "tv"))
                .Select(item => LocalTitle.From(item, kind ?? "movie")).ToArray();
            notice = titles.Count == 0 ? "No hay resultados." : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (TmdbException ex) when (!ct.IsCancellationRequested) { CatalogError(ex); }
    }

    private async Task OpenAsync(LocalTitle title, int? requestedSeason = null, int? requestedEpisode = null)
    {
        Switch("detail");
        detail = null;
        detailType = title.Type;
        watchProviders = null;
        episodes = [];
        heading = title.Name;
        notice = "Cargando ficha…";
        var ct = Start();
        try
        {
            var item = await Catalog.GetDetailAsync(title.Type, title.Id, State.Profile.Language, ct);
            ct.ThrowIfCancellationRequested();
            if (item is null || item.Adult) { notice = "Ficha no disponible."; return; }
            detail = item;
            notice = null;
            if (title.Type == "tv")
            {
                var seasons = item.Seasons ?? [];
                var selected = seasons.FirstOrDefault(value => value.SeasonNumber == requestedSeason) ??
                    seasons.FirstOrDefault(value => value.SeasonNumber > 0) ?? seasons.FirstOrDefault();
                episode = 0;
                if (selected is not null)
                    await ReadSeasonAsync(selected.SeasonNumber, requestedEpisode, ct);
            }
            ct.ThrowIfCancellationRequested();
            if (title.Type == "movie" || requestedEpisode is > 0 && episode == requestedEpisode)
                await PlayAsync();
            else
                watchProviders = await Catalog.GetWatchProvidersAsync(title.Type, title.Id, State.Profile.Region, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (TmdbException ex) when (!ct.IsCancellationRequested) { CatalogError(ex); }
    }

    private async Task ReadSeasonAsync(int number, int? requested, CancellationToken ct)
    {
        season = number;
        var result = await Catalog.GetSeasonAsync(detail!.Id, number, State.Profile.Language, ct);
        ct.ThrowIfCancellationRequested();
        episodes = result?.Episodes ?? [];
        episode = episodes.FirstOrDefault(item => item.EpisodeNumber == requested)?.EpisodeNumber ?? 0;
    }

    private async Task ChangeSeasonAsync(ChangeEventArgs args)
    {
        if (!int.TryParse(args.Value?.ToString(), out var number)) return;
        ResetPlayer();
        episodes = [];
        episode = 0;
        var ct = Start();
        try { await ReadSeasonAsync(number, null, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (TmdbException ex) when (!ct.IsCancellationRequested) { CatalogError(ex); }
    }

    private async Task ChangeEpisode(ChangeEventArgs args)
    {
        if (!int.TryParse(args.Value?.ToString(), out var number)) return;
        operation?.Cancel();
        episode = number;
        ResetPlayer();
        notice = null;
        if (number > 0) await PlayAsync();
    }

    private SourceQuery PlaybackQuery() => new(detail!.DisplayTitle, detail.OriginalTitle ?? detail.OriginalName,
        detail.DisplayDate?.Split('-')[0], detailType, preferredAudio, detail.OriginalLanguage,
        detail.Id, detail.ImdbId ?? detail.ExternalIds?.ImdbId);

    private async Task PlayAsync()
    {
        if (detail is null || (detailType == "tv" && episode <= 0)) return;
        var ct = Start();
        ResetPlayer();
        notice = "Buscando vídeo…";
        playingEpisode = detailType == "tv" ? new(season, episode) : null;
        var experience = State.Data.Experience.GetValueOrDefault(State.Profile.Id);
        var saved = State.Data.PlaybackPreferences.GetValueOrDefault($"{State.Profile.Id}:{detailType}:{detail.Id}");
        preferredAudio = saved?.Language ?? State.Profile.PreferredPlaybackLanguage ?? experience?.Audio ?? "en-US";
        preferredSubtitle = saved?.SubtitleLanguage ?? experience?.Subtitles ?? (detail.OriginalLanguage == "es" ? "off" : "es");
        subtitleOffset = saved?.Offset ?? 0;
        try
        {
            var result = await Sources.ResolveAsync(PlaybackQuery(), playingEpisode,
                State.Data.ExtraProviders.GetValueOrDefault(State.Profile.Id),
                State.Data.Providers.GetValueOrDefault(State.Profile.Id), ct);
            ct.ThrowIfCancellationRequested();
            options = result.Sources.OrderByDescending(item => saved?.ProviderId is not null && item.SourceId == saved.ProviderId)
                .ThenByDescending(item => item.LanguageCode == preferredAudio).ToArray();
            if (options.Length > 0)
            {
                Select(0);
                notice = null;
                await OpenProviderAsync();
            }
            else
                notice = result.Failures.Length == 0 ? "Los proveedores no encontraron vídeo." :
                    $"No hay vídeo disponible. Falló la consulta de {string.Join(", ", result.Failures)}.";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private void Select(int index)
    {
        sourceIndex = index;
        source = options[index];
        session = Guid.NewGuid().ToString("N");
        registerPlayer = source.Mode == PlaybackMode.Direct;
    }

    private async Task OpenProviderAsync()
    {
        if (source is not { Mode: PlaybackMode.Embed, Url: { } url } embed) return;
        try { await ProviderPlayer.OpenAsync(url, embed.Provider ?? "Reproductor"); }
        catch (InvalidOperationException) { notice = "No se pudo abrir la vista del proveedor."; }
    }

    private async Task OpenNativeAsync()
    {
        if (source is not { Mode: PlaybackMode.Direct, Url: { } url }) return;
        try { await ProviderPlayer.OpenNativeAsync(url, CurrentPosition is { Percent: < 100 } saved ? saved.Seconds : 0); }
        catch (InvalidOperationException) { notice = "No se pudo abrir la fuente en el reproductor nativo."; }
    }

    private async Task ChangeSource(ChangeEventArgs args)
    {
        if (int.TryParse(args.Value?.ToString(), out var index) && index >= 0 && index < options.Length)
        {
            Select(index);
            await OpenProviderAsync();
        }
    }

    private async Task LoadSubtitlesAsync()
    {
        var ct = Start();
        notice = "Buscando subtítulos…";
        var query = PlaybackQuery();
        try
        {
            IReadOnlyList<SubtitleCue> found = [];
            if (SubDl.Enabled)
                found = await SubDl.FindAsync(query, playingEpisode, ct, SubtitleLookupLanguage);
            if (found.Count == 0 && OpenSubs.Enabled)
            {
                var results = await OpenSubs.SearchAsync(query, playingEpisode, SubtitleLookupLanguage, ct);
                if (results.FirstOrDefault() is { } match) found = await OpenSubs.DownloadAsync(match, ct);
            }
            ct.ThrowIfCancellationRequested();
            subtitles = found;
            notice = found.Count == 0 ? "Sin subtítulos compatibles. Comprueba las claves en Ajustes." : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            if (!ct.IsCancellationRequested) notice = "Falló la consulta de subtítulos.";
        }
    }

    private LocalPlayback? CurrentPosition => detail is null ? null : State.Recent.FirstOrDefault(item =>
        item.Title.Type == detailType && item.Title.Id == detail.Id && item.Season == playingEpisode?.Season && item.Episode == playingEpisode?.Number);
    private bool CurrentIsWatched => CurrentPosition is { Percent: >= 100 };

    private async Task ToggleSeenAsync()
    {
        if (!CurrentIsWatched) { await SavePlaybackProgressAsync(session, 100, true, 0, null, 0); return; }
        var previous = CurrentPosition!;
        await State.ChangeAsync(data =>
        {
            var history = data.History[State.Profile.Id];
            var index = history.IndexOf(previous);
            if (index >= 0) history[index] = previous with { Seconds = 0, Percent = 0, Date = DateTimeOffset.UtcNow };
        });
    }

    [JSInvokable]
    public async Task SavePlaybackProgressAsync(string playback, double percent, bool ended,
        double? seconds, double? duration, double effective)
    {
        if (source is null || detail is null || playback != session || !double.IsFinite(percent)) return;
        var date = DateTimeOffset.UtcNow;
        await State.RecordAsync(State.Profile.Id, new(LocalTitle.From(detail, detailType), playingEpisode?.Season,
            playingEpisode?.Number, seconds is { } value && double.IsFinite(value) ? Math.Max(0, value) : 0,
            ended ? 100 : Math.Clamp(percent, 0, 99.9), date, duration));
    }

    private void ShowSettings()
    {
        Switch("settings");
        profileName = State.Profile.Name;
        language = State.Profile.Language;
        region = State.Profile.Region;
        profilePlaybackLanguage = State.Profile.PreferredPlaybackLanguage ?? "en-US";
        syncPairing = "";
    }

    private async Task SwitchProfileAsync(ChangeEventArgs args)
    {
        if (!int.TryParse(args.Value?.ToString(), out var id) || !State.Data.Profiles.Any(item => item.Id == id)) return;
        await State.ChangeAsync(data => data.ProfileId = id);
        ShowSettings();
    }

    private Task SaveProfileAsync() => State.ChangeAsync(data =>
    {
        var index = data.Profiles.FindIndex(item => item.Id == data.ProfileId);
        var name = profileName.Trim();
        var code = region.Trim().ToUpperInvariant();
        if (index >= 0 && name.Length > 0 && code.Length == 2 && code.All(char.IsAsciiLetter))
            data.Profiles[index] = data.Profiles[index] with { Name = name, Language = language, Region = code,
                PreferredPlaybackLanguage = profilePlaybackLanguage };
    });

    private async Task AddProfileAsync()
    {
        await State.ChangeAsync(data =>
        {
            var id = data.Profiles.Max(item => item.Id) + 1;
            data.Profiles.Add(new(id, string.IsNullOrWhiteSpace(profileName) ? $"Perfil {id}" : profileName.Trim(),
                PreferredPlaybackLanguage: profilePlaybackLanguage));
            data.ProfileId = id;
        });
        ShowSettings();
    }

    private Task ToggleProviderAsync(string id, bool enabled) => State.ChangeAsync(data =>
    {
        if (data.Providers.GetValueOrDefault(data.ProfileId) is { } choices)
            choices.RemoveAll(provider => provider.Id == id);
        if (!data.ExtraProviders.TryGetValue(data.ProfileId, out var providers))
            data.ExtraProviders[data.ProfileId] = providers = [];
        if (enabled) providers.Add(id);
        else providers.Remove(id);
    });

    private bool IsProviderEnabled(string id) =>
        State.Data.Providers.GetValueOrDefault(State.Profile.Id)?.FirstOrDefault(item => item.Id == id)?.Enabled ??
        (State.Data.ExtraProviders.GetValueOrDefault(State.Profile.Id)?.Contains(id) == true);

    private Task ToggleFavoriteAsync(LocalTitle title) => State.ChangeAsync(data =>
    {
        if (!data.Favorites.TryGetValue(data.ProfileId, out var favorites)) data.Favorites[data.ProfileId] = favorites = [];
        if (favorites.RemoveAll(item => item.Type == title.Type && item.Id == title.Id) == 0) favorites.Insert(0, title);
    });

    private async Task SaveKeysAsync()
    {
        try
        {
            var values = new[] { tmdb, subdl, openKey, openToken };
            for (var index = 0; index < values.Length; index++)
            {
                if (string.IsNullOrWhiteSpace(values[index])) continue;
                var key = MobileServices.Keys[index];
                var value = values[index].Trim();
                await Secrets.WriteAsync(key, value);
                Configuration[key] = value;
            }
            tmdb = subdl = openKey = openToken = "";
            await HomeAsync();
        }
        catch (Exception)
        {
            notice = "El llavero de iOS no pudo guardar las claves de StreamHub.";
        }
    }

    private void CatalogError(TmdbException error) => notice = error.Message.Contains("(401)", StringComparison.Ordinal)
        ? "TMDB rechazó el token. Revísalo en Ajustes."
        : "No se pudo consultar TMDB. Comprueba tu conexión.";

    public void Dispose()
    {
        syncLifetime?.Cancel();
        syncLifetime?.Dispose();
        operation?.Cancel();
        operation?.Dispose();
        callback?.Dispose();
    }
}
