using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StreamHub.Models;
using StreamHub.Services;

namespace StreamHub.Mobile;

public sealed partial class Main
{
    private string view = "home", detailType = "movie";
    private string profileName = "", language = "es-ES", region = "ES";
    private string profilePlaybackLanguage = "en-US", syncPairing = "";
    private string? syncAddress;
    private string? syncStatus;
    private bool scanningQr;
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
    private PlaybackSegment? IntroSegment;
    private bool resetScroll;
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
        syncAddress = await LibrarySync.AddressAsync(id);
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
            var profile = State.Profile.Id;
            await LibrarySync.ConfigureAsync(profile, syncPairing);
            syncPairing = "";
            syncAddress = await LibrarySync.AddressAsync(profile);
            await SyncNowAsync();
        }
        catch (ArgumentException ex) { syncStatus = ex.Message; }
        catch (Exception) { syncStatus = "No se pudo guardar el código en el llavero."; }
    }

    private async Task ScanSyncAsync()
    {
        if (scanningQr || Services.GetService(typeof(IPairingScanner)) is not IPairingScanner scanner) return;
        var profile = State.Profile.Id;
        scanningQr = true;
        try
        {
            var code = await scanner.ScanAsync();
            if (code is null || profile != State.Profile.Id) return;
            syncPairing = code;
            await ConnectSyncAsync();
        }
        catch (InvalidOperationException ex)
        {
            syncStatus = ex.Message;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            syncStatus = "El lector de QR no respondió. Puedes vincular pegando el código que muestra el PC.";
        }
        finally { scanningQr = false; }
    }

    private async Task DisconnectSyncAsync()
    {
        await LibrarySync.DisconnectAsync(State.Profile.Id);
        syncPairing = "";
        syncAddress = null;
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
        if (resetScroll)
        {
            resetScroll = false;
            await JS.InvokeVoidAsync("streamHubMobile.scrollTop");
        }
        if (observeCatalogTail && CurrentCatalog is { More: true, Loading: false, Error: null } listing)
        {
            observeCatalogTail = false;
            callback ??= DotNetObjectReference.Create(this);
            await JS.InvokeVoidAsync("streamHubMobile.observeCatalog", catalogTail, callback, listing.Id, listing.Page);
        }
        if (!registerPlayer || source is null) return;
        registerPlayer = false;
        callback ??= DotNetObjectReference.Create(this);
        await JS.InvokeVoidAsync("streamHubPlaybackProgress.register", player, callback);
    }

    private void Switch(string tab)
    {
        operation?.Cancel();
        view = tab;
        resetScroll = true;
        observeCatalogTail = false;
        notice = null;
        sheet = null;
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
        finishedSeries = [];
        if (tab == "list") libraryFilter = "list";
        if (string.IsNullOrWhiteSpace(Configuration[MobileServices.TmdbKey])) return;
        var ct = Start();
        var profile = State.Profile;
        var finish = tab is "list" or "space" ? LoadFinishedSeriesAsync(profile, ct) : Task.CompletedTask;
        var pending = State.List.Concat(State.Favorites).Concat(State.Recent.Select(item => item.Title))
            .Concat(State.Collections.SelectMany(list => list.Items))
            .Where(title => title.Name.EndsWith($" #{title.Id}", StringComparison.Ordinal))
            .DistinctBy(title => (title.Type, title.Id)).ToArray();
        if (pending.Length == 0) { await finish; return; }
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
        finally { await finish; }
    }

    private async Task LoadFinishedSeriesAsync(LocalProfile profile, CancellationToken ct, bool onlyWatchlist = false)
    {
        var listed = State.List.Where(item => item.Type == "tv").Select(item => item.Id).ToHashSet();
        var candidates = State.Recent.Where(item => item.Title.Type == "tv" && item.Percent >= 100 &&
                (!onlyWatchlist || listed.Contains(item.Title.Id)))
            .GroupBy(item => item.Title.Id).ToArray();
        var complete = new System.Collections.Concurrent.ConcurrentBag<int>();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        try
        {
            await Parallel.ForEachAsync(candidates, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
                async (group, token) =>
                {
                    var watched = group.Select(item => (item.Season, item.Episode)).ToHashSet();
                    if (watched.Contains((null, null))) { complete.Add(group.Key); return; }
                    try
                    {
                        var title = await Catalog.GetDetailAsync("tv", group.Key, profile.Language, token);
                        if (title?.Seasons is not { } seasons) return;
                        var aired = 0;
                        foreach (var season in seasons.Where(item => item.SeasonNumber > 0 && item.EpisodeCount > 0))
                        {
                            var detail = await Catalog.GetSeasonAsync(group.Key, season.SeasonNumber, profile.Language, token);
                            if (detail?.Episodes is not { Count: > 0 } episodes) return;
                            foreach (var episode in episodes)
                            {
                                if (!DateOnly.TryParse(episode.AirDate, out var date)) return;
                                if (date > today) continue;
                                if (!watched.Contains((season.SeasonNumber, episode.EpisodeNumber))) return;
                                aired++;
                            }
                        }
                        if (aired > 0) complete.Add(group.Key);
                    }
                    catch (TmdbException) { }
                });
            if (!ct.IsCancellationRequested && State.Profile.Id == profile.Id) finishedSeries = complete.ToHashSet();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private void ResetPlayer()
    {
        CancelCountdown();
        source = null;
        options = [];
        subtitles = [];
        IntroSegment = null;
        session = "";
    }

    private async Task OpenAsync(LocalTitle title, int? requestedSeason = null, int? requestedEpisode = null)
    {
        if (title.Type == "person") { await OpenPersonAsync(title); return; }
        RememberReturn();
        Switch("detail");
        detail = null;
        detailType = title.Type;
        watchProviders = null;
        episodes = [];
        detailLogo = null;
        related = [];
        expanded = false;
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
                    seasons.FirstOrDefault(value => value.SeasonNumber > 0 && !SeasonComplete(value)) ??
                    seasons.FirstOrDefault(value => value.SeasonNumber > 0) ?? seasons.FirstOrDefault();
                episode = 0;
                if (selected is not null)
                    await ReadSeasonAsync(selected.SeasonNumber, requestedEpisode, ct);
            }
            ct.ThrowIfCancellationRequested();
            _ = LoadDetailExtrasAsync(item, title.Type, ct);
            if (requestedEpisode is > 0 && episode == requestedEpisode)
                await PlayAsync();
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

    private async Task ChangeSeasonAsync(int number)
    {
        ResetPlayer();
        episodes = [];
        episode = 0;
        var ct = Start();
        try { await ReadSeasonAsync(number, null, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (TmdbException ex) when (!ct.IsCancellationRequested) { CatalogError(ex); }
    }

    private async Task ChangeEpisode(int number)
    {
        if (!episodes.Any(item => item.EpisodeNumber == number && IsAired(item))) return;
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
        var preferredProvider = PreferredProvider;
        preferredAudio = saved?.Language ?? State.Profile.PreferredPlaybackLanguage ?? experience?.Audio ?? "en-US";
        preferredSubtitle = saved?.SubtitleLanguage ?? experience?.Subtitles ?? (detail.OriginalLanguage == "es" ? "off" : "es");
        subtitleOffset = saved?.Offset ?? 0;
        try
        {
            var result = await Sources.ResolveAsync(PlaybackQuery(), playingEpisode,
                State.Data.ExtraProviders.GetValueOrDefault(State.Profile.Id),
                State.Data.Providers.GetValueOrDefault(State.Profile.Id), ct);
            ct.ThrowIfCancellationRequested();
            options = result.Sources.OrderByDescending(item => preferredProvider is not null && item.SourceId == preferredProvider)
                .ThenByDescending(item => saved?.ProviderId is not null && item.SourceId == saved.ProviderId)
                .ThenByDescending(item => item.LanguageCode == preferredAudio).ToArray();
            if (options.Length > 0)
            {
                Select(0);
                if (source?.Mode == PlaybackMode.Direct) _ = LoadIntroAsync(query: PlaybackQuery(), playbackSession: session, ct);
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
        var current = session;
        var resume = CurrentPosition is { Percent: < 100, Seconds: > 0 } previous ? previous.Seconds : 0;
        try { await ProviderPlayer.OpenAsync(url, embed.Provider ?? "Reproductor", new(resume, (seconds, duration, ended) =>
            InvokeAsync(async () =>
            {
                await SavePlaybackProgressAsync(current, seconds * 100 / duration, ended, seconds, duration, 0);
                StateHasChanged();
            }))); }
        catch (InvalidOperationException) { notice = "No se pudo abrir la vista del proveedor."; }
    }

    private async Task OpenNativeAsync()
    {
        if (source is not { Mode: PlaybackMode.Direct, Url: { } url }) return;
        try { await ProviderPlayer.OpenNativeAsync(url, CurrentPosition is { Percent: < 100 } saved ? saved.Seconds : 0); }
        catch (InvalidOperationException) { notice = "No se pudo abrir la fuente en el reproductor nativo."; }
    }

    private async Task ChangeSource(int index)
    {
        if (index >= 0 && index < options.Length)
        {
            sheet = null;
            Select(index);
            if (source?.Mode == PlaybackMode.Direct)
                _ = LoadIntroAsync(PlaybackQuery(), session, operation?.Token ?? CancellationToken.None);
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

    private LocalPlayback? CurrentPosition => detail is null ? null : Position(LocalTitle.From(detail, detailType),
        detailType == "tv" ? season : null, detailType == "tv" ? episode : null);
    private bool CurrentIsWatched => CurrentPosition is { Percent: >= 100 };

    private async Task ToggleSeenAsync()
    {
        if (detail is null || detailType == "tv" && episode <= 0) return;
        await MarkAsync(LocalTitle.From(detail, detailType), detailType == "tv" ? season : null,
            detailType == "tv" ? episode : null, !CurrentIsWatched);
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
        if (ended && source?.Mode == PlaybackMode.Direct) await CountDownAsync(playback);
    }

    private void ShowSettings()
    {
        Switch("settings");
        profileName = State.Profile.Name;
        language = State.Profile.Language;
        region = State.Profile.Region;
        profilePlaybackLanguage = State.Profile.PreferredPlaybackLanguage ?? "en-US";
        syncPairing = "";
        photoStatus = null;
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

    private IEnumerable<IMediaSourceProvider> EnabledProviders => Sources.Enabled(
        State.Data.ExtraProviders.GetValueOrDefault(State.Profile.Id),
        State.Data.Providers.GetValueOrDefault(State.Profile.Id));

    private string? PreferredProvider => State.Data.PreferredProviders.GetValueOrDefault(State.Profile.Id) is { } id
        && EnabledProviders.Any(provider => provider.Id == id) ? id : null;

    private Task ChangePreferredProviderAsync(ChangeEventArgs args)
    {
        var id = args.Value as string;
        if (!string.IsNullOrEmpty(id) && !EnabledProviders.Any(provider => provider.Id == id))
            return Task.CompletedTask;

        return State.ChangeAsync(data =>
        {
            if (string.IsNullOrEmpty(id))
                data.PreferredProviders.Remove(data.ProfileId);
            else
                data.PreferredProviders[data.ProfileId] = id;
        });
    }

    private Task ToggleProviderAsync(string id, bool enabled) => State.ChangeAsync(data =>
    {
        if (!enabled && data.PreferredProviders.GetValueOrDefault(data.ProfileId) == id)
            data.PreferredProviders.Remove(data.ProfileId);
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
        countdown?.Cancel();
    }
}
