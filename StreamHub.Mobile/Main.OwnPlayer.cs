using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StreamHub.Services;

namespace StreamHub.Mobile;

// El reproductor de StreamHub (reproductor-propio.js, el mismo de Big Picture y de la tele) en el móvil, el iPhone y Agile TV:
// el vídeo directo, y el de un servidor que el visor pasa a StreamHub, se ven en él. Sus menús leen las marcas ocultas de
// PlayerMarkup (subtítulos de StreamHub, «Añadir subtítulos», capítulos) y lo que necesita del móvil lo pide por aquí
// (window.streamHubOwnHost en mobile.js): un fallo al reproducir y escuchar la voz en el PC para sincronizar.
public sealed partial class Main
{
    private bool ownSubtitleSearch, ownSubtitleMiss;

    /// <summary>Minuto en el que arranca: el guardado, salvo que ya estuviera vista.</summary>
    private double OwnStart => ResumePercent is < 95 && ResumeSeconds is { } seconds and > 5 ? seconds : 0;

    // Con el PC vinculado lo escucha el PC (whisper); sin él, el propio aparato (Silero VAD con el audio que decodifica la plataforma).
    private bool SpeechSyncAvailable => LibrarySync.CanTranslate(State.Profile.Id) || Provider.GetService(typeof(IAudioDecoder)) is not null;

    // Catálogo de Koddo para cualquier servidor (el de su reproductor) y el puesto («auto»: su inglés traducido); versiones de
    // OpenSubtitles para «Otra versión». Lo leen los menús del reproductor como en Big Picture (select ocultos de PlayerMarkup).
    private IReadOnlyList<KoddoSubtitle> koddoList = [];
    private string koddoActive = "", koddoKey = "";
    private Task<IReadOnlyList<KoddoSubtitle>>? koddoLoad;
    private IReadOnlyList<OpenSubtitle> versionList = [];
    private string versionActive = "";

    private static string KoddoBase(string lang) => lang.Split('-')[0].ToLowerInvariant();

    private string KoddoJson => source?.SourceId == KoddoSource.ProviderId ? "[]" :
        JsonSerializer.Serialize(koddoList.Select(item => new { i = item.Index, lang = item.Lang, name = item.Name, hi = item.HearingImpaired }));

    private async Task<IReadOnlyList<KoddoSubtitle>> KoddoCatalogAsync(SourceQuery query, SourceEpisode? episode, CancellationToken ct)
    {
        var key = query.MediaType + ":" + query.Title + ":" + query.Year + ":" + episode?.Season + "x" + episode?.Number;
        if (key != koddoKey || koddoLoad is null)
        {
            koddoKey = key;
            koddoList = [];
            koddoLoad = LoadKoddoCatalogAsync(query, episode, key);
        }
        try { return await koddoLoad.WaitAsync(TimeSpan.FromSeconds(25), ct); }
        catch (TimeoutException) { return []; }
    }

    private async Task<IReadOnlyList<KoddoSubtitle>> LoadKoddoCatalogAsync(SourceQuery query, SourceEpisode? episode, string key)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            var list = await KoddoSubs.CatalogAsync(query, episode, timeout.Token);
            if (key == koddoKey) { koddoList = list; await InvokeAsync(StateHasChanged); }
            return list;
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or InvalidDataException or JsonException or IOException)
        {
            return [];
        }
    }

    /// <summary>Al empezar un vídeo directo: el catálogo de Koddo para el menú, aunque los subtítulos estén desactivados.</summary>
    private void PreloadKoddoCatalog()
    {
        if (source?.Mode != PlaybackMode.Direct || detail is null) return;
        _ = KoddoCatalogAsync(PlaybackQuery(), playingEpisode, CancellationToken.None);
    }

    /// <summary>Inglés → español: en el PC vinculado si lo hay; si no, en el propio aparato (Opus-MT, el mismo modelo del PC).</summary>
    private async Task<IReadOnlyList<SubtitleCue>> TranslateEnglishAsync(IReadOnlyList<SubtitleCue> english, CancellationToken ct)
    {
        if (english.Count == 0) return [];
        if (LibrarySync.CanTranslate(State.Profile.Id))
        {
            try
            {
                var remote = await LibrarySync.TranslateAsync(State.Profile.Id, english, ct);
                if (remote.Count > 0) return remote;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or JsonException or InvalidOperationException) { }
        }
        void Show(string text) => _ = InvokeAsync(() => { notice = text; StateHasChanged(); });
        OnDeviceModels.Status += Show;
        try { return await OnDeviceModels.TranslateAsync(english, ct); }
        finally
        {
            OnDeviceModels.Status -= Show;
            _ = InvokeAsync(() => { if (notice?.Contains("este aparato", StringComparison.Ordinal) == true || notice?.StartsWith("Bajando el", StringComparison.Ordinal) == true) notice = null; StateHasChanged(); });
        }
    }

    private async Task<IReadOnlyList<SubtitleCue>> TranslateKoddoEnglishAsync(SourceQuery query, SourceEpisode? episode, IReadOnlyList<KoddoSubtitle> list, CancellationToken ct)
    {
        foreach (var item in list.Where(item => KoddoBase(item.Lang) == "en").OrderBy(item => item.HearingImpaired).Take(2))
        {
            IReadOnlyList<SubtitleCue> english = [];
            try { english = await KoddoSubs.DownloadAsync(query, episode, item, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException or HttpRequestException or InvalidDataException) { }
            if (english.Count == 0) continue;
            var translated = await TranslateEnglishAsync(english, ct);
            if (translated.Count > 0) return translated;
        }
        return [];
    }

    /// <summary>Uno del catálogo de Koddo elegido en el menú del reproductor («auto»: su inglés traducido).</summary>
    private async Task SelectKoddoAsync(ChangeEventArgs args)
    {
        var value = args.Value?.ToString() ?? "";
        if (detail is null || source?.Mode != PlaybackMode.Direct) return;
        var revision = ++subtitleRevision;
        var playback = session;
        var query = PlaybackQuery();
        var episode = playingEpisode;
        ownSubtitleSearch = true;
        StateHasChanged();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        try
        {
            IReadOnlyList<SubtitleCue> cues = [];
            if (value == "auto") cues = await TranslateKoddoEnglishAsync(query, episode, koddoList, timeout.Token);
            else if (int.TryParse(value, out var index) && koddoList.FirstOrDefault(item => item.Index == index) is { } item)
                cues = await KoddoSubs.DownloadAsync(query, episode, item, timeout.Token);
            if (revision != subtitleRevision || playback != session) return;
            if (cues.Count > 0) { subtitles = cues; koddoActive = value; }
            else notice = value == "auto" ? "No se pudo traducir el inglés de Koddo." : "Koddo no dejó descargar ese subtítulo.";
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or InvalidDataException or IOException or JsonException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            if (revision == subtitleRevision) notice = "Koddo no dejó descargar ese subtítulo.";
        }
        finally { ownSubtitleSearch = false; StateHasChanged(); }
    }

    /// <summary>«Otra versión: …» (OpenSubtitles) del menú del reproductor.</summary>
    private async Task SelectVersionAsync(ChangeEventArgs args)
    {
        var value = args.Value?.ToString() ?? "";
        if (versionList.FirstOrDefault(v => v.FileId.ToString(CultureInfo.InvariantCulture) == value) is not { } version) return;
        var revision = ++subtitleRevision;
        var playback = session;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        try
        {
            var cues = await OpenSubs.DownloadAsync(version, timeout.Token);
            if (revision != subtitleRevision || playback != session || cues.Count == 0) return;
            subtitles = cues;
            koddoActive = "";
            versionActive = value;
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or InvalidDataException or IOException or JsonException)
        {
            notice = "OpenSubtitles no dejó descargar esa versión.";
        }
        finally { StateHasChanged(); }
    }

    /// <summary>«Español - StreamHub» a propósito: los proveedores (OpenSubtitles, SubDL), saltando Koddo.</summary>
    private async Task AddProviderSubtitlesAsync()
    {
        if (ownSubtitleSearch || source?.Mode != PlaybackMode.Direct) return;
        ownSubtitleSearch = true;
        StateHasChanged();
        try { await LoadSubtitlesAsync(++subtitleRevision, session, "es", showStatus: false, skipKoddo: true); }
        finally { ownSubtitleSearch = false; ownSubtitleMiss = subtitles.Count == 0; StateHasChanged(); }
    }

    private string SkipSegmentsJson => JsonSerializer.Serialize(skipSegments.Select(part => new { kind = part.Kind, start = part.Start, end = part.End }));

    private bool HasNextEpisode => detailType == "tv" && (episodes.Any(item => item.EpisodeNumber > episode && IsAired(item)) ||
        detail?.Seasons?.Any(item => item.SeasonNumber > season) == true);

    private bool HasPreviousEpisode => detailType == "tv" && episodes.Any(item => item.EpisodeNumber > 0 && item.EpisodeNumber < episode);

    // Los subtítulos de StreamHub sin el ajuste del móvil: el reproductor lleva el suyo (±0,5 s y con la voz) por título.
    private string OwnSubtitlesJson => JsonSerializer.Serialize(subtitles.Take(20000)
        .Select(cue => new { start = Math.Max(0, cue.Start), end = cue.End, text = cue.Text }));

    private string OwnSubtitleState => subtitles.Count > 0 ? "listos" : ownSubtitleSearch ? "buscando" : ownSubtitleMiss ? "nada:no encontrados" : "";

    /// <summary>«Añadir subtítulos en español» del menú del reproductor.</summary>
    private async Task AddSubtitlesFromPlayerAsync()
    {
        if (ownSubtitleSearch || source?.Mode != PlaybackMode.Direct) return;
        preferredSubtitle = "es";
        ownSubtitleSearch = true;
        ownSubtitleMiss = false;
        StateHasChanged();
        try { await LoadSubtitlesAsync(++subtitleRevision, session, "es", showStatus: false); }
        finally
        {
            ownSubtitleSearch = false;
            ownSubtitleMiss = subtitles.Count == 0;
            StateHasChanged();
        }
    }

    /// <summary>⏮ del reproductor: guarda el minuto y va al capítulo anterior de la temporada.</summary>
    private async Task PreviousEpisodeAsync()
    {
        if (detail is null || detailType != "tv") return;
        var previousSession = session;
        if (source is not null)
        {
            try
            {
                var point = await JS.InvokeAsync<PlaybackCheckpoint?>("streamHubPlaybackProgress.checkpoint", player);
                if (point is not null && point.Duration > 0)
                    await SavePlaybackProgressAsync(previousSession, point.Seconds * 100 / point.Duration,
                        point.Ended, point.Seconds, point.Duration, point.Effective);
            }
            catch (JSException) { }
        }
        if (session != previousSession) return;
        var previous = episodes.Where(item => item.EpisodeNumber > 0 && item.EpisodeNumber < episode)
            .Select(item => item.EpisodeNumber).DefaultIfEmpty(0).Max();
        if (previous > 0) await ChangeEpisode(previous);
    }

    /// <summary>El reproductor no pudo con el vídeo: el de un servidor vuelve a su página; uno directo avisa.</summary>
    [JSInvokable]
    public Task OwnPlayerFailedAsync(string url, string reason) => InvokeAsync(async () =>
    {
        Console.WriteLine("[StreamHub] mi reproductor falló: " + reason);
        if (source is not { Mode: PlaybackMode.Direct, Url: { } playing } || playing.AbsoluteUri != url) return;
        await OnDirectError();
        StateHasChanged();
    });

    /// <summary>«Sincronizar con la voz»: el PC vinculado escucha el vídeo (el original del servidor, si va por el intermediario).</summary>
    [JSInvokable]
    public async Task<OwnSpeechResult> OwnPlayerSpeechAsync(string url)
    {
        var cues = subtitles;
        if (cues.Count < 40 || source is not { Mode: PlaybackMode.Direct, Url: { } video } || video.AbsoluteUri != url)
            return new(false, 1, 0);
        var (target, referer) = video.IsLoopback && ownVideo is { } own && own.Local == video ? (own.Original, own.Referer) : (video, null);
        var ct = operation?.Token ?? CancellationToken.None;
        if (LibrarySync.CanTranslate(State.Profile.Id))
        {
            try
            {
                var found = await LibrarySync.SyncSpeechAsync(State.Profile.Id, target, referer, cues, ct);
                if (found is { } sync) return new(true, sync.Rate, sync.Shift);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException or InvalidOperationException) { }
        }
        // Sin PC (o sin respuesta): el propio aparato. Con el intermediario del móvil se lee por él (sus cookies y Referer).
        if (Provider.GetService(typeof(IAudioDecoder)) is not IAudioDecoder decoder) return new(false, 1, 0);
        try
        {
            void Show(string text) => _ = InvokeAsync(() => { notice = text; StateHasChanged(); });
            OnDeviceModels.Status += Show;
            try
            {
                var found = await new OnDeviceSpeech(decoder).SyncAsync(video, video.IsLoopback ? null : referer, cues, ct);
                return found is { } sync ? new(true, sync.Rate, sync.Shift) : new(false, 1, 0);
            }
            finally { OnDeviceModels.Status -= Show; _ = InvokeAsync(() => { if (notice?.StartsWith("Bajando el", StringComparison.Ordinal) == true) notice = null; StateHasChanged(); }); }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or InvalidOperationException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            return new(false, 1, 0);
        }
    }

    /// <summary>Pantalla completa del reproductor (la hace el CSS; el sistema gira y esconde sus barras).</summary>
    [JSInvokable]
    public void OwnPlayerFullscreen(bool on) => ProviderPlayer.SetImmersive(on);

    public sealed record OwnSpeechResult(bool Ok, double Rate, double Shift);
}
