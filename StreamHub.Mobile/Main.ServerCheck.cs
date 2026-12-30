using System.Net;
using StreamHub.Services;

namespace StreamHub.Mobile;

// Comprobación en segundo plano de los servidores del selector: al abrirlo se pide cada uno (4 a la vez)
// y se marca si responde, si el vídeo ya no existe o si no contesta. No cambia el servidor que estás viendo
// ni la salud guardada: solo informa y manda al final los que seguro no van.
public sealed partial class Main
{
    private enum ServerCheckState { Checking, Ok, Gone, Down }

    // Perezoso: si el sistema no admite esta configuración, no debe impedir que Main arranque (TypeInitializationException en iPhone).
    private static readonly Lazy<HttpClient> ServerCheckClient = new(CreateServerCheckClient);
    private static HttpClient ServerCheckHttp => ServerCheckClient.Value;
    private static readonly string[] DeletedMarkers =
    [
        "file was deleted", "file not found", "video not found", "has been removed", "no longer available",
        "file is no longer", "video is unavailable", "archivo no encontrado", "el video no existe", "video has been deleted",
        "the file you are looking for", "file has been removed"
    ];

    private readonly Dictionary<Uri, ServerCheckState> serverChecks = [];
    private string? serverCheckSession;
    private CancellationTokenSource? serverCheckCancel;

    private static HttpClient CreateServerCheckClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(9) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "es-ES,es;q=0.9");
        return client;
    }

    private void StartServerCheck()
    {
        if (serverCheckSession == session && serverChecks.Count > 0) return;
        serverCheckCancel?.Cancel();
        serverCheckCancel = new CancellationTokenSource();
        serverCheckSession = session;
        serverChecks.Clear();
        _ = CheckServersAsync(session, [.. options], serverCheckCancel.Token);
    }

    private void RecheckServers()
    {
        serverChecks.Clear();
        serverCheckSession = null;
        StartServerCheck();
    }

    private async Task CheckServersAsync(string? current, PlaybackSource[] list, CancellationToken ct)
    {
        var targets = list.Select(item => item.Url)
            .Where(url => url is { IsAbsoluteUri: true } && url.Scheme is "http" or "https")
            .Select(url => url!).Distinct().ToArray();
        foreach (var url in targets) serverChecks[url] = ServerCheckState.Checking;
        await InvokeAsync(StateHasChanged);
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(targets.Select(async url =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            ServerCheckState state;
            try { state = await ProbeServerAsync(url, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            finally { gate.Release(); }
            await InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || session != current) return;
                serverChecks[url] = state;
                StateHasChanged();
            });
        })).ConfigureAwait(false);
    }

    private static async Task<ServerCheckState> ProbeServerAsync(Uri url, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Referrer = new Uri(url.GetLeftPart(UriPartial.Authority) + "/");
            using var response = await ServerCheckHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var status = (int)response.StatusCode;
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) return ServerCheckState.Gone;
            // 403/429/503 suelen ser la protección anti‑bots: el visor sí puede pasar, así que no se marca como caído.
            if (status is 403 or 429 or 503) return ServerCheckState.Ok;
            if (status >= 500) return ServerCheckState.Down;
            var media = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!media.Contains("html", StringComparison.OrdinalIgnoreCase)) return ServerCheckState.Ok;
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[96 * 1024];
            var read = 0;
            while (read < buffer.Length && await stream.ReadAsync(buffer.AsMemory(read), ct) is var n && n > 0) read += n;
            var text = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
            return DeletedMarkers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase))
                ? ServerCheckState.Gone : ServerCheckState.Ok;
        }
        catch (HttpRequestException) { return ServerCheckState.Down; }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or TypeInitializationException) { return ServerCheckState.Ok; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return ServerCheckState.Down; }
    }

    private bool ServerKnownBad(PlaybackSource option) => EmbedAvailability.IsUnavailable(option) ||
        option.Url is { } url && serverChecks.GetValueOrDefault(url, ServerCheckState.Ok) is ServerCheckState.Gone or ServerCheckState.Down;

    // «No disponible»: el propio servidor ha dicho que no tiene el vídeo (VixSrc, VidRock); manda sobre «responde».
    private string? ServerCheckNote(PlaybackSource option) => EmbedAvailability.IsUnavailable(option) ? "✗ " + EmbedAvailability.Unavailable :
        option.Url is { } url && serverChecks.TryGetValue(url, out var state)
        ? state switch
        {
            ServerCheckState.Checking => "comprobando…",
            ServerCheckState.Ok => "✓ responde",
            ServerCheckState.Gone => "✗ vídeo borrado",
            _ => "✗ no responde"
        }
        : null;

    private string ServerCheckSummary()
    {
        var known = serverChecks.Values.Count(state => state != ServerCheckState.Checking);
        if (serverChecks.Count == 0) return "";
        var ok = serverChecks.Values.Count(state => state == ServerCheckState.Ok);
        return known < serverChecks.Count
            ? $"Comprobando servidores… {known} de {serverChecks.Count}"
            : $"{ok} de {serverChecks.Count} servidores responden";
    }
}
