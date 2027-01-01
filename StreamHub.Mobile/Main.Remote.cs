using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace StreamHub.Mobile;

public partial class Main
{
    // Mando a distancia del PC principal. Solo existe mientras el PC reproduce algo: el aviso de arriba aparece y desaparece solo.
    private MobileLibrarySync.RemoteState? remote;
    private bool remoteOpen, remotePad, remotePadPending, remoteStarted;
    private double? remoteSeek;
    private string? remoteNotice, remoteServerSeen;
    private DateTime remoteHoldUntil, remoteNoticeUntil;
    // ±10 s y la barra: el minuto pedido se mantiene hasta que el PC lo confirma (antes la barra volvía atrás un momento).
    private double? remoteWantTime;
    private DateTime remoteWantAt;
    private ElementReference padElement;
    private CancellationTokenSource? remoteLoop;
    private readonly SemaphoreSlim padGate = new(1, 1);
    private int padDx, padDy, padWheel;
    // «Ver el PC»: la imagen del PC para hacer tú la verificación del servidor tocando en ella.
    private bool remoteScreen;
    private string? remoteScreenImage;
    private CancellationTokenSource? remoteScreenLoop;
    private ElementReference screenElement;
    private bool remoteScreenPending;
    private bool remoteVerificationSeen;

    private void StartRemote()
    {
        if (remoteStarted) return;
        remoteStarted = true;
        remoteLoop = new CancellationTokenSource();
        _ = RemoteLoopAsync(remoteLoop.Token);
    }

    private void StopRemote()
    {
        remoteLoop?.Cancel();
        remoteLoop?.Dispose();
        remoteLoop = null;
    }

    private async Task RemoteLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var next = importRequired || State.Profile is null ? null
                    : await LibrarySync.RemoteStateAsync(State.Profile.Id, ct);
                await InvokeAsync(() => ApplyRemote(next));
                await Task.Delay(remoteOpen ? 1100 : 3500, ct);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { await Task.Delay(5000, CancellationToken.None); }
        }
    }

    private void ApplyRemote(MobileLibrarySync.RemoteState? next)
    {
        // Mientras se arrastra la barra o justo después de pulsar, se mantiene lo que ve la persona.
        if (remoteSeek is not null) return;
        var held = DateTime.UtcNow < remoteHoldUntil && remote is not null && next is not null;
        if (held) next = next! with { Pausado = remote!.Pausado };
        if (remoteWantTime is { } wanted && next is not null)
        {
            var elapsed = (DateTime.UtcNow - remoteWantAt).TotalSeconds;
            var expected = wanted + (next.Pausado ? 0 : elapsed);
            if (elapsed > 6 || Math.Abs(next.Tiempo - expected) < 2.5) remoteWantTime = null;
            else next = next with { Tiempo = Math.Clamp(expected, 0, Math.Max(next.Duracion, 1)) };
        }
        if (next is null && remote is not null)
        {
            if (remoteOpen) remoteNotice = "La reproducción en el PC terminó.";
            remoteOpen = false;
            remotePad = false;
        }
        var current = next?.Servidores?.FirstOrDefault(server => server.Actual)?.Etiqueta;
        if (current is not null && remoteServerSeen is not null && current != remoteServerSeen && !held)
        {
            remoteNotice = "El PC cambió de servidor.";
            remoteNoticeUntil = DateTime.UtcNow.AddSeconds(8);
        }
        remoteServerSeen = current ?? (next is null ? null : remoteServerSeen);
        if (remoteNotice is not null && remoteNoticeUntil < DateTime.UtcNow && next is not null) remoteNotice = null;
        // Verificación nueva: se abre el mando con el botón «No soy un robot» (una vez por verificación).
        if (next?.Verificacion == true && !remoteVerificationSeen)
        {
            remoteVerificationSeen = true;
            remoteOpen = true;
            remoteCheckboxStatus = null;
        }
        if (next?.Verificacion != true) { remoteVerificationSeen = false; remoteCheckboxStatus = null; }
        if (next is null && remoteScreen) ToggleRemoteScreen();
        remote = next;
        StateHasChanged();
    }

    private async Task OpenRemoteAsync()
    {
        remoteOpen = true;
        remoteNotice = null;
        await Task.CompletedTask;
    }

    private void CloseRemote()
    {
        remoteOpen = false;
        remotePad = false;
        if (remoteScreen) ToggleRemoteScreen();
    }

    private async Task RemoteSendAsync(string action, string? value = null, double number = 0)
    {
        if (remote is null) return;
        if (action is "pausa" or "reproducir")
        {
            remote = remote with { Pausado = action == "pausa" };
            remoteHoldUntil = DateTime.UtcNow.AddSeconds(5);
        }
        else if (action == "pantalla")
        {
            remote = remote with { Completa = !remote.Completa };
            remoteHoldUntil = DateTime.UtcNow.AddSeconds(3);
        }
        else if (action is "adelante" or "atras")
        {
            remote = remote with { Tiempo = Math.Clamp(remote.Tiempo + (action == "adelante" ? 10 : -10), 0, Math.Max(remote.Duracion, 1)) };
            remoteWantTime = remote.Tiempo;
            remoteWantAt = DateTime.UtcNow;
        }
        else if (action == "servidor" && remote.Servidores is { } servers)
        {
            remote = remote with { Servidores = [.. servers.Select(server => server with { Actual = server.Valor == value })] };
            remoteHoldUntil = DateTime.UtcNow.AddSeconds(4);
            remoteServerSeen = remote.Servidores.FirstOrDefault(server => server.Actual)?.Etiqueta;
        }
        StateHasChanged();
        var ok = await LibrarySync.RemoteCommandAsync(State.Profile.Id, action, value, number, 0, 0, CancellationToken.None);
        if (!ok)
        {
            remoteNotice = "No se pudo enviar la orden al PC.";
            remoteNoticeUntil = DateTime.UtcNow.AddSeconds(5);
            StateHasChanged();
        }
    }

    private Task RemoteToggleAsync() => RemoteSendAsync(remote?.Pausado == true ? "reproducir" : "pausa");

    /// <summary>Subtítulos del PC: «propios-es»/«propios-en» los descargan y los ponen solos; «no» los quita.</summary>
    private async Task RemoteSubtitlesAsync(string value, string? notice = null)
    {
        if (notice is not null) { remoteNotice = notice; remoteNoticeUntil = DateTime.UtcNow.AddSeconds(6); }
        await RemoteSendAsync("subtitulos", value);
    }

    /// <summary>Una pista del reproductor (como en la tele): primero se quitan los de StreamHub para que no salgan dos.</summary>
    // Pistas del servidor: español e inglés a la vista; el resto se despliega con «Otros idiomas».
    private bool remoteOtherTracks;
    private static readonly System.Text.RegularExpressions.Regex MainSubtitleLanguage = new(
        @"span|espa|castell|latin|latam|^es\b|^es-|^spa|engl|^en\b|^en-|^eng",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private async Task RemoteSubtitleTrackAsync(MobileLibrarySync.RemoteOption track)
    {
        await RemoteSendAsync("subtitulos", "propios-no");
        await Task.Delay(350);
        await RemoteSubtitlesAsync(track.Valor, "Subtítulos: " + track.Etiqueta);
    }

    private Task RemoteAudioAsync(MobileLibrarySync.RemoteOption audio)
    {
        if (remote?.Audios is { } list)
        {
            remote = remote with { Audios = [.. list.Select(item => item with { Actual = item.Valor == audio.Valor })] };
            remoteHoldUntil = DateTime.UtcNow.AddSeconds(4);
        }
        remoteNotice = "Audio: " + audio.Etiqueta;
        remoteNoticeUntil = DateTime.UtcNow.AddSeconds(5);
        return RemoteSendAsync("audio", audio.Valor);
    }

    private void RemoteSeekPreview(ChangeEventArgs args)
    {
        if (double.TryParse(args.Value?.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value))
            remoteSeek = Math.Clamp(value / 1000d, 0, 1);
    }

    private async Task RemoteSeekCommitAsync(ChangeEventArgs args)
    {
        if (!double.TryParse(args.Value?.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value)) return;
        var fraction = Math.Clamp(value / 1000d, 0, 1);
        remoteSeek = null;
        if (remote is not null)
        {
            remote = remote with { Tiempo = fraction * remote.Duracion };
            remoteWantTime = remote.Tiempo;
            remoteWantAt = DateTime.UtcNow;
        }
        remoteHoldUntil = DateTime.UtcNow.AddSeconds(2);
        await LibrarySync.RemoteCommandAsync(State.Profile.Id, "ir", null, fraction, 0, 0, CancellationToken.None);
    }

    private void RemoteTogglePad()
    {
        remotePad = !remotePad;
        remotePadPending = remotePad;
    }

    private void ToggleRemoteScreen()
    {
        remoteScreen = !remoteScreen;
        remoteScreenLoop?.Cancel();
        remoteScreenLoop?.Dispose();
        remoteScreenLoop = null;
        if (!remoteScreen) { remoteScreenImage = null; return; }
        remotePad = false;
        remoteScreenPending = true;
        remoteScreenLoop = new CancellationTokenSource();
        _ = RemoteScreenLoopAsync(remoteScreenLoop.Token);
    }

    private async Task RemoteScreenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && State.Profile is { } profile)
        {
            try
            {
                var image = await LibrarySync.RemoteScreenAsync(profile.Id, ct);
                if (image is not null)
                    await InvokeAsync(() => { remoteScreenImage = "data:image/jpeg;base64," + Convert.ToBase64String(image); StateHasChanged(); });
                await Task.Delay(700, ct);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { await Task.Delay(2000, CancellationToken.None); }
        }
    }

    private string? remoteCheckboxStatus;
    private bool remoteCheckboxBusy;

    /// <summary>«No soy un robot»: el PC hace un clic real en la casilla de la verificación; si pide más, «Ver el PC».</summary>
    private async Task RemoteCheckboxAsync()
    {
        if (remoteCheckboxBusy || State.Profile is not { } profile) return;
        remoteCheckboxBusy = true;
        remoteCheckboxStatus = $"Marcando la casilla en {RemoteDevice}…";
        StateHasChanged();
        var result = await LibrarySync.RemoteCheckboxAsync(profile.Id, CancellationToken.None);
        remoteCheckboxStatus = result switch
        {
            "hecho" when remote?.Reto == true => $"Reto de imágenes o audio: hazlo con «Ver {RemoteDevice}».",
            "hecho" => "Hecho. Si ahora pide imágenes o audio, hazlo con «Ver el PC».",
            "sin-casilla" => "El PC no ve la casilla. Ábrela con «Ver el PC» y toca donde esté.",
            "sin-respuesta" => "El PC no contestó. Comprueba que StreamHub está abierto en él.",
            _ => "No se pudo hablar con el PC."
        };
        remoteCheckboxBusy = false;
        StateHasChanged();
    }

    /// <summary>Toque en la imagen del PC (fracciones de la imagen): el PC hace el clic ahí.</summary>
    [JSInvokable]
    public async Task ScreenTapAsync(double x, double y)
    {
        if (!remoteScreen || State.Profile is not { } profile || !double.IsFinite(x) || !double.IsFinite(y)) return;
        await LibrarySync.RemoteClickAsync(profile.Id, Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1), CancellationToken.None);
    }

    private async Task RemoteAfterRenderAsync()
    {
        if (remoteScreen && remoteScreenPending && remoteScreenImage is not null)
        {
            remoteScreenPending = false;
            try { await JS.InvokeVoidAsync("streamHubMobile.attachScreen", screenElement, callback); }
            catch (JSException) { }
        }
        if (remotePad && remotePadPending)
        {
            remotePadPending = false;
            try { await JS.InvokeVoidAsync("streamHubMobile.attachPad", padElement, callback); }
            catch (JSException) { }
        }
    }

    /// <summary>Movimiento del dedo en el panel táctil (agrupado en la página): se suma y se envía en orden, sin atascar la red.</summary>
    [JSInvokable]
    public async Task PadAsync(int dx, int dy, string kind)
    {
        if (remote is null) return;
        switch (kind)
        {
            case "move": Interlocked.Add(ref padDx, dx); Interlocked.Add(ref padDy, dy); break;
            case "wheel": Interlocked.Add(ref padWheel, dy); break;
            case "click": await LibrarySync.RemoteCommandAsync(State.Profile.Id, "clic", null, 0, 0, 0, CancellationToken.None); return;
            case "rightclick": await LibrarySync.RemoteCommandAsync(State.Profile.Id, "clic-derecho", null, 0, 0, 0, CancellationToken.None); return;
            default: return;
        }
        if (!await padGate.WaitAsync(0)) return;
        try
        {
            while (true)
            {
                var x = Interlocked.Exchange(ref padDx, 0);
                var y = Interlocked.Exchange(ref padDy, 0);
                var wheel = Interlocked.Exchange(ref padWheel, 0);
                if (x == 0 && y == 0 && wheel == 0) break;
                if (x != 0 || y != 0)
                    await LibrarySync.RemoteCommandAsync(State.Profile.Id, "raton", null, 0, Math.Clamp(x, -400, 400), Math.Clamp(y, -400, 400), CancellationToken.None);
                if (wheel != 0)
                    await LibrarySync.RemoteCommandAsync(State.Profile.Id, "rueda", null, 0, 0, Math.Clamp(wheel, -400, 400), CancellationToken.None);
            }
        }
        finally { padGate.Release(); }
    }

    private static string RemoteClock(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}" : $"{span.Minutes}:{span.Seconds:00}";
    }

    private double RemoteFraction => remoteSeek ?? (remote is { Duracion: > 0 } r ? Math.Clamp(r.Tiempo / r.Duracion, 0, 1) : 0);
}
