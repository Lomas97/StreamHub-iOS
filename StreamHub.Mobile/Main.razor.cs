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
    private string tmdb = "", subdl = "", openKey = "", openToken = "";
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

    protected override async Task OnInitializedAsync()
    {
        try
        {
            await State.LoadAsync();
            foreach (var key in MobileServices.Keys)
                Configuration[key] = await Secrets.ReadAsync(key);
            if (string.IsNullOrEmpty(Configuration[MobileServices.TmdbKey]))
            {
                ShowSettings();
                notice = "Introduce el token de lectura de TMDB para activar el catálogo.";
            }
            else await HomeAsync();
        }
        catch (Exception ex)
        {
            ShowSettings();
            notice = ex is IOException or JsonException ? "No se pudieron leer los datos guardados de StreamHub." :
                "No se pudieron leer las claves del iPhone.";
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
        episode = episodes.FirstOrDefault(item => item.EpisodeNumber == requested)?.EpisodeNumber ??
            episodes.FirstOrDefault()?.EpisodeNumber ?? 0;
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

    private void ChangeEpisode(ChangeEventArgs args)
    {
        if (!int.TryParse(args.Value?.ToString(), out var number)) return;
        operation?.Cancel();
        episode = number;
        ResetPlayer();
        notice = null;
    }

    private SourceQuery PlaybackQuery() => new(detail!.DisplayTitle, detail.OriginalTitle ?? detail.OriginalName,
        detail.DisplayDate?.Split('-')[0], detailType, "en-US", detail.OriginalLanguage,
        detail.Id, detail.ImdbId ?? detail.ExternalIds?.ImdbId);

    private async Task PlayAsync()
    {
        if (detail is null || (detailType == "tv" && episode <= 0)) return;
        var ct = Start();
        ResetPlayer();
        notice = "Buscando vídeo…";
        playingEpisode = detailType == "tv" ? new(season, episode) : null;
        try
        {
            var result = await Sources.ResolveAsync(PlaybackQuery(), playingEpisode,
                State.Data.ExtraProviders.GetValueOrDefault(State.Profile.Id), ct);
            ct.ThrowIfCancellationRequested();
            options = result.Sources;
            if (options.Length > 0)
            {
                Select(0);
                notice = null;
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
        registerPlayer = true;
    }

    private void ChangeSource(ChangeEventArgs args)
    {
        if (int.TryParse(args.Value?.ToString(), out var index) && index >= 0 && index < options.Length)
            Select(index);
    }

    private async Task LoadSubtitlesAsync()
    {
        var ct = Start();
        notice = "Buscando subtítulos en español…";
        var query = PlaybackQuery();
        try
        {
            IReadOnlyList<SubtitleCue> found = [];
            if (SubDl.Enabled)
                found = await SubDl.FindAsync(query, playingEpisode, ct);
            if (found.Count == 0 && OpenSubs.Enabled)
            {
                var results = await OpenSubs.SearchAsync(query, playingEpisode, "es", ct);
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

    private Task MarkSeenAsync() => SavePlaybackProgressAsync(session, 100, true, 0, null, 0);

    [JSInvokable]
    public async Task SavePlaybackProgressAsync(string playback, double percent, bool ended,
        double? seconds, double? duration, double effective)
    {
        if (source is null || detail is null || playback != session || !double.IsFinite(percent)) return;
        var date = DateTimeOffset.UtcNow;
        await State.RecordAsync(State.Profile.Id, new(LocalTitle.From(detail, detailType), playingEpisode?.Season,
            playingEpisode?.Number, seconds is { } value && double.IsFinite(value) ? Math.Max(0, value) : 0,
            ended ? 100 : Math.Clamp(percent, 0, 99.9), date));
    }

    private void ShowSettings()
    {
        Switch("settings");
        profileName = State.Profile.Name;
        language = State.Profile.Language;
        region = State.Profile.Region;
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
            data.Profiles[index] = new(data.ProfileId, name, language, code);
    });

    private async Task AddProfileAsync()
    {
        await State.ChangeAsync(data =>
        {
            var id = data.Profiles.Max(item => item.Id) + 1;
            data.Profiles.Add(new(id, $"Perfil {id}"));
            data.ProfileId = id;
        });
        ShowSettings();
    }

    private Task ToggleProviderAsync(string id, bool enabled) => State.ChangeAsync(data =>
    {
        if (!data.ExtraProviders.TryGetValue(data.ProfileId, out var providers))
            data.ExtraProviders[data.ProfileId] = providers = [];
        if (enabled) providers.Add(id);
        else providers.Remove(id);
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
        operation?.Cancel();
        operation?.Dispose();
        callback?.Dispose();
    }
}
