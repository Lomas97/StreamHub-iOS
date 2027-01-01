using System.Globalization;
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
    private LocalProfile? profileDraftBase;
    private string profilePlaybackLanguage = "", initialProfilePlaybackLanguage = "", syncPairing = "";
    private string? syncAddress;
    private string? syncStatus;
    private bool changingSyncLink;
    private int syncLinkRevision;
    private int? pendingSyncProfile;
    private bool scanningQr;
    private CancellationTokenSource? syncLifetime;
    private string tmdb = "", subdl = "", openKey = "", openToken = "";
    private string personalManifestToken = "";
    private string? personalManifestStatus;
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
    private int subtitleRevision;
    private CancellationTokenSource? subtitleLookup;
    private string session = "";
    private string? completedPlayback, autoNextPlayback;
    private DateTimeOffset playbackStartedAt;
    private string? statisticsSession;
    private int playbackProfileId, playbackAutoNextSeconds;
    private double sourceEffectiveSeconds, previousSourcesEffectiveSeconds;
    private ElementReference player;
    private bool registerPlayer;
    private DotNetObjectReference<Main>? callback;
    private CancellationTokenSource? operation;
    private PlaybackSegment[] skipSegments = [];
    private bool resetScroll;
    private string SubtitleLookupLanguage => preferredSubtitle == "off" ? "es" : preferredSubtitle;
    protected override async Task OnInitializedAsync()
    {
        syncLifetime = new CancellationTokenSource();
        _ = RunConfigurationAsync(syncLifetime.Token);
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
                "No se pudieron leer las claves guardadas en el dispositivo.";
        }
    }

    private async Task InitializeCatalogAsync()
    {
        foreach (var key in MobileServices.Keys)
            Configuration[key] = await Secrets.ReadAsync(key);
        // El token compartido sustituye al guardado, salvo que el usuario haya puesto el suyo en Ajustes.
        if (TmdbDefaultToken.Value is { } sharedCatalog && await Secrets.ReadAsync(MobileServices.TmdbOwnToken) != "1")
            Configuration[MobileServices.TmdbKey] = sharedCatalog;
        await Remote.WaitForInitialServiceCacheAsync(syncLifetime!.Token);
        if (string.IsNullOrEmpty(Configuration[MobileServices.TmdbKey]))
        {
            ShowSettings();
            notice = "Introduce el token de lectura de TMDB para activar el catálogo.";
        }
        else await HomeAsync();
        _ = RunSyncAsync(syncLifetime!.Token);
    }

    private async Task RunConfigurationAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            do { await Remote.RefreshAsync(ct); } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private Task SavePersonalManifestTokenAsync() => ChangePersonalManifestTokenAsync(remove: false);
    private Task RemovePersonalManifestTokenAsync() => ChangePersonalManifestTokenAsync(remove: true);

    private async Task ChangePersonalManifestTokenAsync(bool remove)
    {
        if (!Remote.UsesPrivateGitHub) return;
        var token = remove ? "" : personalManifestToken.Trim();
        if (!remove && !SignedManifestStore.ValidReadToken(token))
        {
            personalManifestStatus = "Introduce un token de GitHub de permisos granulares.";
            return;
        }
        try
        {
            await Secrets.WriteAsync(MobileServices.PersonalManifestToken, token);
            personalManifestToken = "";
            personalManifestStatus = remove ? "Token eliminado." : "Token de lectura guardado.";
            if (syncLifetime is { } lifetime) await Remote.RefreshAsync(lifetime.Token, manual: true);
        }
        catch (OperationCanceledException) when (syncLifetime?.IsCancellationRequested != false) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            personalManifestStatus = "No se pudo actualizar el token en el llavero.";
        }
    }

    private async Task RunSyncAsync(CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(25);
        var previousProfile = 0;
        var nextJoin = DateTime.MinValue;
        var lastFailed = false;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // PC principal en la wifi: se busca al abrir, cada 3 min y al minuto de un fallo (p. ej. si cambió de IP).
                if (DateTime.UtcNow >= nextJoin && !changingSyncLink)
                {
                    var joined = 0;
                    try { joined = await LibrarySync.AutoJoinAsync(ct); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { }
                    nextJoin = DateTime.UtcNow.AddMinutes(3);
                    if (joined > 0)
                    {
                        syncLinkRevision++;
                        await InvokeAsync(async () =>
                        {
                            syncAddress = await LibrarySync.AddressAsync(State.Profile.Id);
                            StateHasChanged();
                        });
                    }
                }
                await InvokeAsync(async () =>
                {
                    var profile = State.Profile.Id;
                    if (profile != previousProfile) delay = TimeSpan.FromSeconds(25);
                    previousProfile = profile;
                    var result = await SyncNowAsync(ct);
                    delay = result is { Succeeded: false }
                        ? TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 120))
                        : TimeSpan.FromSeconds(25);
                    if (result is { Succeeded: false } && !lastFailed) nextJoin = DateTime.UtcNow.AddSeconds(60);
                    lastFailed = result is { Succeeded: false };
                });
                // Tras un fallo se espera más, pero un cambio hecho aquí o volver a la app sincronizan al momento.
                await LibrarySync.WaitAsync(previousProfile, delay, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    [JSInvokable]
    public void WakeSync() => LibrarySync.Wake();

    private async Task<MobileLibrarySync.Result?> SyncNowAsync(CancellationToken ct = default)
    {
        if (changingSyncLink) return null;
        var linkRevision = syncLinkRevision;
        var before = State.Profile;
        var id = before.Id;
        HashSet<(int Id, int? Season, int? Episode)> SeenEpisodes() =>
            State.Recent.Where(x => x.Title.Type == "tv" && x.Percent >= 100)
                .Select(x => (x.Title.Id, x.Season, x.Episode)).ToHashSet();
        var seenBefore = view is "home" or "list" or "space" ? SeenEpisodes() : null;
        var calendarBefore = view is "home" or "calendar" ? State.FollowedSeries().ToArray() : null;
        var result = await LibrarySync.SyncAsync(id, ct);
        if (result is null || ct.IsCancellationRequested || State.Profile.Id != id) return null;
        var profile = State.Profile;
        if (view == "settings" && profileDraftBase is { } draftBase && draftBase.Id == id && profile != before)
        {
            if (profileName == draftBase.Name) profileName = profile.Name;
            if (language == draftBase.Language) language = profile.Language;
            if (region == draftBase.Region) region = profile.Region;
            if (profilePlaybackLanguage == initialProfilePlaybackLanguage)
                initialProfilePlaybackLanguage = profilePlaybackLanguage = profile.PreferredPlaybackLanguage ?? "";
            profileDraftBase = profile;
        }
        var pending = result is { Succeeded: false, Address: not null } ? id : (int?)null;
        var statusChanged = linkRevision == syncLinkRevision &&
            (result.Address != syncAddress || result.Message != syncStatus || pendingSyncProfile != pending);
        if (statusChanged)
        {
            syncAddress = result.Address;
            pendingSyncProfile = pending;
            syncStatus = result.Message;
        }
        if (result.Succeeded && seenBefore is not null && !seenBefore.SetEquals(SeenEpisodes()))
            await LoadFinishedSeriesAsync(profile, ct, onlyWatchlist: view == "home" && !HideSeen);
        if (statusChanged || profile != before ||
            (result.Succeeded && view is ("list" or "space" or "history" or "home" or "settings")))
            StateHasChanged();
        if (result.Succeeded && calendarBefore is not null && view is ("home" or "calendar") &&
            !calendarBefore.SequenceEqual(State.FollowedSeries()))
            await LoadCalendarAsync(ct);
        return linkRevision == syncLinkRevision ? result : null;
    }

    private int collectionPickerVersion;
    private string? collectionNotice;

    private async Task AddToCollectionAsync(LocalTitle title, ChangeEventArgs args)
    {
        if (args.Value is not string { Length: > 0 } id) return;
        var profile = State.Profile.Id;
        collectionPickerVersion++;
        try
        {
            await State.ChangeAsync(data =>
            {
                var collection = data.Collections.GetValueOrDefault(profile)?.Find(list => list.SyncId == id)
                    ?? throw new InvalidOperationException("La lista ya no est? disponible.");
                if (collection.Items.Any(item => item.Type == title.Type && item.Id == title.Id)) return;
                if (collection.Items.Count >= 300) throw new InvalidOperationException("La lista admite hasta 300 t?tulos.");
                collection.Items.Add(title);
            });
            collectionNotice = "T?tulo guardado en la lista.";
        }
        catch (InvalidOperationException ex) { collectionNotice = ex.Message; }
        catch (IOException) { collectionNotice = "No se pudo guardar la biblioteca."; }
    }

    private async Task ConnectSyncAsync()
    {
        if (changingSyncLink) return;
        var profile = State.Profile.Id;
        var pairing = syncPairing;
        changingSyncLink = true;
        syncLinkRevision++;
        try
        {
            await LibrarySync.ConfigureAsync(profile, pairing);
            if (profile != State.Profile.Id) return;
            var address = await LibrarySync.AddressAsync(profile);
            if (profile != State.Profile.Id) return;
            if (syncPairing == pairing) syncPairing = "";
            syncAddress = address;
            pendingSyncProfile = null;
            syncStatus = "Vínculo guardado.";
        }
        catch (ArgumentException ex)
        {
            if (profile == State.Profile.Id) syncStatus = ex.Message;
            return;
        }
        catch (Exception)
        {
            if (profile == State.Profile.Id) syncStatus = "No se pudo guardar el código en el llavero.";
            return;
        }
        finally { changingSyncLink = false; }
        await SyncNowAsync();
    }

    private async Task ScanSyncAsync()
    {
        if (changingSyncLink || scanningQr || Services.GetService(typeof(IPairingScanner)) is not IPairingScanner scanner) return;
        var profile = State.Profile.Id;
        var linkRevision = syncLinkRevision;
        scanningQr = true;
        try
        {
            var code = await scanner.ScanAsync();
            if (code is null || linkRevision != syncLinkRevision || profile != State.Profile.Id) return;
            syncPairing = code;
            await ConnectSyncAsync();
        }
        catch (InvalidOperationException ex)
        {
            if (profile == State.Profile.Id && linkRevision == syncLinkRevision) syncStatus = ex.Message;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (profile == State.Profile.Id && linkRevision == syncLinkRevision)
                syncStatus = "El lector de QR no respondió. Puedes vincular pegando el código que muestra el PC.";
        }
        finally { scanningQr = false; }
    }

    private async Task DisconnectSyncAsync()
    {
        if (changingSyncLink) return;
        changingSyncLink = true;
        syncLinkRevision++;
        try { await RemoveSyncLinkAsync(); }
        finally { changingSyncLink = false; }
    }

    private async Task RemoveSyncLinkAsync()
    {
        var profile = State.Profile.Id;
        try { await LibrarySync.DisconnectAsync(profile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
            System.Security.Cryptography.CryptographicException)
        {
            if (profile != State.Profile.Id) return;
            syncStatus = "No se pudo completar la desvinculación. La biblioteca permanece en este dispositivo.";
            try
            {
                var address = await LibrarySync.AddressAsync(profile);
                if (profile != State.Profile.Id) return;
                syncAddress = address;
                if (address is null)
                {
                    pendingSyncProfile = null;
                    syncStatus = "Credencial eliminada. Queda pendiente terminar la desvinculación local.";
                }
            }
            catch (Exception readError) when (readError is IOException or UnauthorizedAccessException or InvalidOperationException or
                System.Security.Cryptography.CryptographicException or JsonException) { }
            return;
        }
        if (profile != State.Profile.Id) return;
        syncPairing = "";
        syncAddress = null;
        pendingSyncProfile = null;
        syncStatus = "Vínculo borrado. La biblioteca permanece en este dispositivo.";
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
            notice = "Se importó la copia. No se pudieron leer las claves guardadas en el dispositivo.";
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await HomeWidgetAfterRenderAsync();
        await RemoteAfterRenderAsync();
        if (firstRender)
        {
            if (Tv) TvFirstRender(); else StartRemote();
            callback ??= DotNetObjectReference.Create(this);
            await JS.InvokeVoidAsync("streamHubMobile.enablePreviews", callback);
        }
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
        ClosePreview();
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
        try { await ResolvePendingNamesAsync(profile, ct); }
        finally { await finish; }
    }

    // Títulos sincronizados que solo traen el número («Película #614722»): se piden a TMDb y se guardan con su nombre.
    private async Task ResolvePendingNamesAsync(LocalProfile profile, CancellationToken ct)
    {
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
        skipSegments = [];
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
        detail.Id, detail.ImdbId ?? detail.ExternalIds?.ImdbId, CatalogLanguage: State.Profile.Language,
        PosterPath: detail.PosterPath, BackdropPath: detail.BackdropPath, IsAnime: detail.Genres.Any(genre => genre.Id == 16));

    private async Task PlayAsync()
    {
        if (detail is null || (detailType == "tv" && episode <= 0)) return;
        var ct = Start();
        ResetPlayer();
        sourceIssue = hdfullIssue = null;
        rejected.Clear();
        notice = "Buscando vídeo…";
        playingEpisode = detailType == "tv" ? new(season, episode) : null;
        playbackStartedAt = DateTimeOffset.UtcNow;
        playbackProfileId = State.Profile.Id;
        playbackAutoNextSeconds = AutoNext;
        statisticsSession = Guid.NewGuid().ToString("N");
        sourceEffectiveSeconds = previousSourcesEffectiveSeconds = 0;
        var experience = State.Data.Experience.GetValueOrDefault(State.Profile.Id);
        var saved = State.Data.PlaybackPreferences.GetValueOrDefault($"{State.Profile.Id}:{detailType}:{detail.Id}");
        var preferredProvider = PreferredProvider;
        preferredAudio = MobilePlaybackOrder.Audio(State.Profile.PreferredPlaybackLanguage, saved?.Language,
            experience?.Audio, detail.OriginalLanguage);
        preferredSubtitle = saved?.SubtitleLanguage ?? experience?.Subtitles ?? (detail.OriginalLanguage == "es" ? "off" : "es");
        subtitleOffset = saved?.Offset ?? 0;
        try
        {
            var result = await Sources.ResolveAsync(PlaybackQuery(), playingEpisode,
                State.Data.ExtraProviders.GetValueOrDefault(State.Profile.Id),
                State.Data.Providers.GetValueOrDefault(State.Profile.Id), ct);
            ct.ThrowIfCancellationRequested();
            hdfullIssue = result.Failures.FirstOrDefault(f => f.StartsWith("HDFull", StringComparison.OrdinalIgnoreCase));
            options = TvOrder([.. Health.Order(MobilePlaybackOrder.Sort(result.Sources, preferredAudio, preferredProvider, saved?.ProviderId))]);
            if (HomeLaunch.Server is { Length: > 0 } wanted)
            {
                // Prueba en el simulador: primero el servidor pedido.
                options = [.. options.OrderBy(option => SourceName(option).Contains(wanted, StringComparison.OrdinalIgnoreCase) ? 0 : 1)];
                Console.WriteLine("[StreamHub] servidores: " + string.Join(", ", options.Select(SourceName)));
            }
            if (options.Length > 0)
            {
                Select(0);
                StartAutomaticFailover();
                _ = LoadIntroAsync(query: PlaybackQuery(), playbackSession: session, ct);
                notice = null;
                LoadPreferredSubtitles();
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
        if (subtitleLookup is { } lookup)
        {
            lookup.Cancel();
            if (notice == SubtitleSearchNotice) notice = null;
        }
        previousSourcesEffectiveSeconds += sourceEffectiveSeconds;
        sourceEffectiveSeconds = 0;
        sourceIndex = index;
        source = options[index];
        session = Guid.NewGuid().ToString("N");
        registerPlayer = source.Mode == PlaybackMode.Direct;
    }

    private async Task OpenProviderAsync() => await OpenProviderAsync(false);

    private async Task OpenProviderAsync(bool cast)
    {
        if (source is not { Mode: PlaybackMode.Embed or PlaybackMode.DesktopPage, Url: { } url } embed) return;
        var current = session;
        var resume = CurrentPosition is { Percent: < 100, Seconds: > 0 } previous ? previous.Seconds : 0;
        var skin = await SkinConfigAsync(embed);
        try { await ProviderPlayer.OpenAsync(url, SourceName(embed), new(resume, (seconds, duration, ended) =>
            InvokeAsync(async () =>
            {
                if (seconds > 0 && session == current) RecordSourceWorked(embed);
                if (embed.SourceId != AnimeCatalog.JkAnimeId || AnimeCatalog.IsJkAnimeEpisode(url, playingEpisode?.Number ?? 1))
                    await SavePlaybackProgressAsync(current, seconds * 100 / duration, ended, seconds, duration, 0);
                StateHasChanged();
            }), embed.SourceId == "hdfull" ? message => PlaybackIssueAsync(current, url, message) : null,
                Title: detail?.DisplayTitle, HasEpisodes: detailType == "tv",
                OpenPanel: panel => OpenNativePanelAsync(current, panel),
                Sources: [.. options.Select(ViewerSourceLabel)], CurrentSource: sourceIndex,
                SwitchSource: index => InvokeAsync(() => session == current ? ChangeSource(index) : Task.CompletedTask),
                AutoNext: AutomaticNextFor(current),
                Shortcut: (seconds, duration) => ViewerShortcutAt(current, seconds, duration), CastOnOpen: cast,
                OwnPlayer: ProviderPlayer.SupportsOwnPlayer && !ownFailed.Contains(OwnKey(embed)) ? video => InvokeAsync(() => UseOwnPlayer(current, embed, video)) : null,
                Skin: skin)); }
        catch (InvalidOperationException) { notice = "No se pudo abrir la vista del proveedor."; }
    }

    // Mi reproductor (Android, como en el PC): el visor ha cogido el vídeo del servidor y lo pasa aquí, al reproductor de
    // StreamHub (subtítulos de Koddo, «Español - StreamHub», ajuste…), por el intermediario del móvil. Al cambiar de servidor se
    // vuelve a abrir el visor y se repite solo. Si aquí no se puede reproducir, se vuelve a la página del servidor (plan B)
    // y ese servidor ya no se intenta en esta sesión de la app.
    private readonly HashSet<string> ownFailed = [];

    // «Mi reproductor encima» en el visor (iPhone): la configuración del reproductor de StreamHub (estilo del perfil, CSS, iconos)
    // con el título y el servidor de esta ficha. Sin ella el visor enseña la página del servidor como siempre.
    private async Task<string?> SkinConfigAsync(PlaybackSource embed)
    {
        if (!ProviderPlayer.SupportsOwnPlayer) return null;
        try
        {
            var config = await JS.InvokeAsync<JsonElement>("streamHubOwnPlayer.skinConfig");
            if (System.Text.Json.Nodes.JsonNode.Parse(config.GetRawText()) is not System.Text.Json.Nodes.JsonObject node) return null;
            node["title"] = detail?.DisplayTitle ?? "";
            node["label"] = SourceName(embed);
            node["episode"] = playingEpisode is { } item ? $"T{item.Season} · E{item.Number}" : "";
            node["report"] = false;
            // En el móvil, siempre el aspecto normal de su reproductor.
            node["style"] = "nocturno";
            node["accent"] = "";
            return node.ToJsonString();
        }
        catch (Exception ex) when (ex is JSException or JsonException or InvalidOperationException or TaskCanceledException) { return null; }
    }
    private PlaybackSource? ownEmbed;
    private static string OwnKey(PlaybackSource option) => (option.SourceId ?? option.Provider ?? "") + "|" + option.Url?.IdnHost;

    private OwnPlayerVideo? ownVideo;

    // Mi reproductor sigue en el minuto en que iba la página del servidor (aún no guardado en el perfil).
    private bool OwnResume => source?.Url is { } playing && ownVideo is { Seconds: > 5, Duration: > 0 } own && own.Local == playing;
    private double? ResumeSeconds => OwnResume ? ownVideo!.Seconds : CurrentPosition?.Seconds;
    private double? ResumePercent => OwnResume ? ownVideo!.Seconds * 100 / ownVideo.Duration : CurrentPosition?.Percent;

    private void UseOwnPlayer(string current, PlaybackSource embed, OwnPlayerVideo video)
    {
        if (session != current || source != embed) return;
        ownEmbed = embed;
        ownVideo = video;
        source = embed with { Mode = PlaybackMode.Direct, Url = video.Local, Format = video.Hls ? StreamType.Hls : StreamType.Mp4 };
        session = Guid.NewGuid().ToString("N");
        registerPlayer = true;
        notice = null;
        LoadPreferredSubtitles();
        StateHasChanged();
    }

    private async Task OwnPlayerFailedAsync()
    {
        if (ownEmbed is not { } embed || source is not { Mode: PlaybackMode.Direct, Url.IsLoopback: true }) return;
        ownFailed.Add(OwnKey(embed));
        ownEmbed = null;
        source = embed;
        session = Guid.NewGuid().ToString("N");
        notice = "Este servidor no va en el reproductor de StreamHub: se abre su página.";
        await OpenProviderAsync();
    }

    // Etiqueta del servidor en el selector del visor nativo: nombre, idioma y el último fallo conocido.
    private string ViewerSourceLabel(PlaybackSource option)
    {
        var issue = option.Url is { } address && rejected.ContainsKey(address) ? " · falló"
            : HealthNote(option) is { } note ? " · " + note : "";
        return $"{SourceName(option)} · {LanguageLabel(option)}{issue}";
    }

    private async Task OpenNativeAsync() => await OpenNativeAsync(ProviderPlayer.SupportsCast);

    // Android: «Chromecast» abre el visor nativo con la lista de Chromecast y manda la película (como AirPlay en el iPhone).
    private async Task OpenNativeAsync(bool cast)
    {
        if (source is not { Mode: PlaybackMode.Direct, Url: { } url } direct || !ProviderPlayer.CanOpenNative(direct)) return;
        var current = session;
        var resume = CurrentPosition is { Percent: < 100 } saved ? saved.Seconds : 0;
        try
        {
            await JS.InvokeVoidAsync("streamHubMobile.pausePlayer", player);
            await ProviderPlayer.OpenNativeWithProgressAsync(direct, detail?.DisplayTitle ?? "Reproductor", resume, new(resume, (seconds, duration, ended) =>
                InvokeAsync(async () =>
                {
                    await SavePlaybackProgressAsync(current, seconds * 100 / duration, ended, seconds, duration, 0);
                    StateHasChanged();
                }), CastOnOpen: cast));
        }
        catch (InvalidOperationException) { notice = "No se pudo abrir la fuente en el reproductor nativo."; }
    }

    private async Task ChangeSource(int index, bool automatic = false)
    {
        if (index >= 0 && index < options.Length)
        {
            if (!automatic) automaticFailover = false;
            sheet = null;
            sourceIssue = null;
            Select(index);
            var choice = options[index];
            if (choice.Url is not null) rejected.Remove(choice.Url);
            if (GroupFor(choice) is not "server") preferredAudio = GroupFor(choice);
            if (detail is not null)
            {
                var key = $"{State.Profile.Id}:{detailType}:{detail.Id}";
                var preference = new LocalPlaybackPreference(choice.SourceId, preferredAudio, preferredSubtitle, subtitleOffset);
                await State.ChangeAsync(data => data.PlaybackPreferences[key] = preference);
                if (source != choice) return;
            }
            _ = LoadIntroAsync(PlaybackQuery(), session, operation?.Token ?? CancellationToken.None);
            LoadPreferredSubtitles();
            await OpenProviderAsync();
        }
    }

    private const string SubtitleSearchNotice = "Buscando subtítulos…";
    private bool UseSubDl => SubDl.Enabled && State.IsSubtitleServiceAllowed("subdl");
    private bool UseOpenSubtitles => OpenSubs.Enabled && State.IsSubtitleServiceAllowed("opensubtitles");

    // Sincronizar con la voz (lo escucha el PC vinculado) y ajuste a mano en «Audio y subtítulos».
    private string? speechSyncStatus;
    private bool speechSyncBusy;

    private async Task SyncSubtitlesWithSpeechAsync(IReadOnlyList<SubtitleCue> cues, Uri video, bool asked)
    {
        if (speechSyncBusy) return;
        var profileId = State.Profile.Id;
        speechSyncBusy = true;
        if (asked) { speechSyncStatus = "Sincronizando con la voz en el PC…"; StateHasChanged(); }
        try
        {
            // Con mi reproductor, el PC escucha el vídeo original del servidor (con su Referer), no el intermediario del móvil.
            var (target, referer) = video.IsLoopback && ownVideo is { } own && own.Local == video ? (own.Original, own.Referer) : (video, null);
            var found = await LibrarySync.SyncSpeechAsync(profileId, target, referer, cues, operation?.Token ?? CancellationToken.None);
            if (!ReferenceEquals(subtitles, cues)) return;
            if (found is not { } sync) { if (asked) speechSyncStatus = "No se pudieron sincronizar solos (hace falta el PC vinculado con ffmpeg)."; return; }
            if (sync.Rate != 1 || sync.Shift != 0)
                subtitles = [.. cues.Select(c => c with { Start = Math.Max(0, c.Start * sync.Rate + sync.Shift), End = c.End * sync.Rate + sync.Shift })];
            speechSyncStatus = sync.Rate == 1 && sync.Shift == 0 ? "Sincronizados con la voz."
                : $"Sincronizados con la voz ({sync.Shift.ToString("+0.0;-0.0", System.Globalization.CultureInfo.GetCultureInfo("es-ES"))} s{(sync.Rate != 1 ? ", otra velocidad" : "")}).";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            if (asked) speechSyncStatus = "No se pudo contactar con el PC para sincronizar.";
        }
        finally
        {
            speechSyncBusy = false;
            StateHasChanged();
        }
    }

    private async Task NudgeSubtitlesAsync(double delta)
    {
        subtitleOffset = Math.Clamp(Math.Round(subtitleOffset + delta, 2), -30, 30);
        if (detail is null) return;
        var key = $"{State.Profile.Id}:{detailType}:{detail.Id}";
        var (sourceId, audio, selected, offset) = (source?.SourceId, preferredAudio, preferredSubtitle, subtitleOffset);
        await State.ChangeAsync(data => data.PlaybackPreferences[key] = new(sourceId, audio, selected, offset));
    }

    private Task SyncSubtitlesNowAsync() => subtitles.Count >= 40 && source is { Mode: PlaybackMode.Direct, Url: { } video }
        ? SyncSubtitlesWithSpeechAsync(subtitles, video, true) : Task.CompletedTask;

    private void LoadPreferredSubtitles()
    {
        PreloadKoddoCatalog();
        if (source?.Mode == PlaybackMode.Direct && subtitles.Count == 0 && preferredSubtitle is "es" or "en")
            _ = LoadSubtitlesAsync(++subtitleRevision, session, preferredSubtitle, showStatus: false);
    }

    private async Task LoadSubtitlesAsync(int revision, string playback, string language, bool showStatus = true, bool skipKoddo = false)
    {
        var playbackToken = operation?.Token ?? CancellationToken.None;
        using var lookup = new CancellationTokenSource();
        subtitleLookup = lookup;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(playbackToken, lookup.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var ct = timeout.Token;
        if (showStatus) notice = SubtitleSearchNotice;
        var query = PlaybackQuery();
        var episode = playingEpisode;
        bool Current() => revision == subtitleRevision && playback == session;
        try
        {
            Task<(IReadOnlyList<SubtitleCue> Cues, bool PrimaryFailed)> SearchAsync(string language) => MobileSubtitleLookup.FindAsync(
                token => UseSubDl ? SubDl.FindAsync(query, episode, token, language) : Task.FromResult<IReadOnlyList<SubtitleCue>>([]),
                async token =>
                {
                    if (!UseOpenSubtitles) return [];
                    var results = await OpenSubs.SearchAsync(query, episode, language, token);
                    // Las demás versiones de OpenSubtitles salen en el menú del reproductor («Otra versión: …»).
                    if (language == "es" && Current()) { versionList = results.Take(8).ToArray(); versionActive = results.FirstOrDefault()?.FileId.ToString(CultureInfo.InvariantCulture) ?? ""; }
                    return results.FirstOrDefault() is { } match ? await OpenSubs.DownloadAsync(match, token) : [];
                }, ct);
            // Primero Koddo (el catálogo de su reproductor, sin cuota): su español o su inglés traducido (en el PC vinculado o,
            // sin PC, en el propio aparato). Su catálogo entero sale en el menú del reproductor, como en Big Picture.
            IReadOnlyList<SubtitleCue> found = [];
            var subDlFailed = false;
            var active = "";
            if (!skipKoddo)
            {
                var list = await KoddoCatalogAsync(query, episode, ct);
                foreach (var item in list.Where(item => KoddoBase(item.Lang) == language).OrderBy(item => item.HearingImpaired).Take(3))
                {
                    try { found = await KoddoSubs.DownloadAsync(query, episode, item, ct); }
                    catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException or HttpRequestException or JsonException or InvalidDataException or OperationCanceledException) { }
                    if (found.Count > 0) { active = item.Index.ToString(CultureInfo.InvariantCulture); break; }
                }
                if (found.Count == 0 && language == "es" && Current())
                {
                    timeout.CancelAfter(TimeSpan.FromMinutes(20));
                    found = await TranslateKoddoEnglishAsync(query, episode, list, ct);
                    if (found.Count > 0) active = "auto";
                }
            }
            if (found.Count == 0 && (UseSubDl || UseOpenSubtitles))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(35));
                (found, subDlFailed) = await SearchAsync(language);
                if (found.Count == 0 && language == "es" && Current())
                {
                    timeout.CancelAfter(TimeSpan.FromMinutes(20));
                    var english = await SearchAsync("en");
                    found = await TranslateEnglishAsync(english.Cues, ct);
                }
            }
            if (!Current()) return;
            subtitles = found;
            koddoActive = active;
            speechSyncStatus = null;
            // La sincronización con la voz la pide el reproductor de StreamHub (OwnPlayerSpeechAsync) y lleva él el ajuste.
            if (showStatus)
                notice = found.Count > 0 ? null : subDlFailed
                    ? "Falló la consulta de SubDL y no se encontraron subtítulos alternativos."
                    : "Sin subtítulos compatibles. Comprueba las claves en Ajustes.";
            else if (found.Count > 0) StateHasChanged();
        }
        catch (OperationCanceledException) when (playbackToken.IsCancellationRequested || lookup.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException or
            InvalidDataException or OperationCanceledException or InvalidOperationException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            if (showStatus && !playbackToken.IsCancellationRequested && !lookup.IsCancellationRequested && Current())
                notice = "Falló la consulta de subtítulos.";
        }
        finally
        {
            if (ReferenceEquals(subtitleLookup, lookup)) subtitleLookup = null;
        }
    }

    private LocalPlayback? CurrentPosition => detail is null ? null : Position(LocalTitle.From(detail, detailType),
        detailType == "tv" ? season : null, detailType == "tv" ? episode : null);
    private bool CurrentIsWatched => CurrentPosition is { Percent: >= 100 };

    private async Task ToggleSeenAsync()
    {
        if (detail is null || detailType == "tv" && episode <= 0) return;
        var target = !CurrentIsWatched;
        await MarkAsync(LocalTitle.From(detail, detailType), detailType == "tv" ? season : null,
            detailType == "tv" ? episode : null, target);
        if (detailType == "movie")
        {
            if (target) markedSeen.Add(("movie", detail.Id));
            else markedSeen.Remove(("movie", detail.Id));
        }
    }

    [JSInvokable]
    public async Task<bool> SavePlaybackProgressAsync(string playback, double percent, bool ended,
        double? seconds, double? duration, double effective)
    {
        if (source is null || detail is null || playback != session ||
            !double.IsFinite(percent) || (!ended && percent <= 0)) return true;
        var alreadyCompleted = playback == completedPlayback;
        var completed = alreadyCompleted || ended || PlaybackCompletion.Reached(seconds, duration, skipSegments);
        if (completed) completedPlayback = playback;
        if (double.IsFinite(effective) && effective is >= 0 and <= 86_400)
            sourceEffectiveSeconds = Math.Max(sourceEffectiveSeconds, effective);
        var date = DateTimeOffset.UtcNow;
        try
        {
            await State.RecordAsync(playbackProfileId, new(LocalTitle.From(detail, detailType), playingEpisode?.Season,
                playingEpisode?.Number, seconds is { } value && double.IsFinite(value) ? Math.Max(0, value) : 0,
                completed ? 100 : Math.Clamp(percent, 0, 99.9), date, duration), playbackStartedAt, statisticsSession,
                Math.Min(previousSourcesEffectiveSeconds + sourceEffectiveSeconds, 86_400));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (completed && !alreadyCompleted && completedPlayback == playback) completedPlayback = null;
            return false;
        }
        if (ended) ScheduleAutoNext(playback);
        return true;
    }

    private void ScheduleAutoNext(string playback)
    {
        if (playback != session || autoNextPlayback == playback || source?.Mode != PlaybackMode.Direct) return;
        autoNextPlayback = playback;
        _ = CountDownAsync(playback);
    }

    private void ShowSettings()
    {
        Switch("settings");
        profileDraftBase = State.Profile;
        profileName = State.Profile.Name;
        language = State.Profile.Language;
        region = State.Profile.Region;
        initialProfilePlaybackLanguage = profilePlaybackLanguage = State.Profile.PreferredPlaybackLanguage ?? "";
        syncPairing = "";
        photoStatus = null;
    }

    private async Task SwitchProfileAsync(ChangeEventArgs args)
    {
        if (!int.TryParse(args.Value?.ToString(), out var id) || !State.Data.Profiles.Any(item => item.Id == id)) return;
        await State.ChangeAsync(data => data.ProfileId = id);
        syncAddress = null;
        syncStatus = null;
        pendingSyncProfile = null;
        ShowSettings();
    }

    private async Task SaveProfileAsync()
    {
        var name = profileName.Trim();
        var code = region.Trim().ToUpperInvariant();
        if (name.Length == 0 || code.Length != 2 || !code.All(char.IsAsciiLetter)) return;
        var id = State.Profile.Id;
        var selectedLanguage = profilePlaybackLanguage;
        var languageEdited = selectedLanguage != initialProfilePlaybackLanguage;
        await State.ChangeAsync(data =>
        {
            var index = data.Profiles.FindIndex(item => item.Id == id);
            if (index < 0) return;
            data.Profiles[index] = data.Profiles[index] with { Name = name, Language = language, Region = code,
                PreferredPlaybackLanguage = languageEdited
                    ? (PlaybackLanguage.IsPreference(selectedLanguage) ? selectedLanguage : null)
                    : data.Profiles[index].PreferredPlaybackLanguage };
        });
        if (State.Profile.Id == id && profilePlaybackLanguage == selectedLanguage)
            initialProfilePlaybackLanguage = profilePlaybackLanguage = State.Profile.PreferredPlaybackLanguage ?? "";
    }

    private async Task AddProfileAsync()
    {
        await State.ChangeAsync(data =>
        {
            var id = data.Profiles.Max(item => item.Id) + 1;
            data.Profiles.Add(new(id, string.IsNullOrWhiteSpace(profileName) ? $"Perfil {id}" : profileName.Trim(),
                PreferredPlaybackLanguage: PlaybackLanguage.IsPreference(profilePlaybackLanguage) ? profilePlaybackLanguage : null));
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

    private Task ToggleFavoriteAsync(LocalTitle title) => State.ToggleFavoriteAsync(title);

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
                if (key == MobileServices.TmdbKey) await Secrets.WriteAsync(MobileServices.TmdbOwnToken, "1");
                Configuration[key] = value;
            }
            tmdb = subdl = openKey = openToken = "";
            await HomeAsync();
        }
        catch (Exception)
        {
            notice = "El almacenamiento seguro no pudo guardar las claves de StreamHub.";
        }
    }

    private void CatalogError(TmdbException error) => notice = error.Message.Contains("(401)", StringComparison.Ordinal)
        ? "TMDB rechazó el token. Revísalo en Ajustes."
        : "No se pudo consultar TMDB. Comprueba tu conexión.";

    public void Dispose()
    {
        TvDispose();
        UnhookHomeLaunch();
        StopRemote();
        subtitleLookup?.Cancel();
        syncLifetime?.Cancel();
        syncLifetime?.Dispose();
        operation?.Cancel();
        operation?.Dispose();
        ClosePreview();
        callback?.Dispose();
        countdown?.Cancel();
    }
}
