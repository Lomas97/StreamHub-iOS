using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using StreamHub.Services;

namespace StreamHub.Mobile;

internal sealed class MobileLibrarySync(HttpClient http, LocalState local, IDeviceSecrets secrets)
{
    private readonly SemaphoreSlim gate = new(1);
    private sealed record Link(Uri Address, string Profile, string Token, string? Fingerprint = null);
    private sealed record Capture(LocalTitle[] Titles, LocalPlayback[] History, LibrarySyncSnapshot? Baseline);
    private static string Key(int profile) => $"StreamHub:Sync:{profile}";

    public async Task<string?> AddressAsync(int profile) => (await ReadLinkAsync(profile))?.Address.AbsoluteUri;

    private async Task<Link?> ReadLinkAsync(int profile)
    {
        var value = await secrets.ReadAsync(Key(profile));
        return string.IsNullOrEmpty(value) ? null : JsonSerializer.Deserialize<Link>(value);
    }

    public async Task ConfigureAsync(int profile, string pairing)
    {
        if (!LanPairingCode.TryParse(pairing, out var code) || code!.Credential.Split('.') is not [var id, var token])
            throw new ArgumentException("Escanea el QR del perfil o pega el código completo que muestra el PC principal.");
        await gate.WaitAsync();
        try
        {
            var previous = await ReadLinkAsync(profile);
            if (previous?.Profile != id)
                await local.ChangeAsync(data => data.SyncBaseline.Remove(profile));
            await secrets.WriteAsync(Key(profile), JsonSerializer.Serialize(new Link(code.Address, id, token, code.Fingerprint)));
        }
        finally { gate.Release(); }
    }

    public async Task DisconnectAsync(int profile)
    {
        await gate.WaitAsync();
        try
        {
            await secrets.WriteAsync(Key(profile), "");
            await local.ChangeAsync(data => data.SyncBaseline.Remove(profile));
        }
        finally { gate.Release(); }
    }

    public async Task<string?> SyncAsync(int profile, CancellationToken ct)
    {
        if (!await gate.WaitAsync(0, ct)) return null;
        try
        {
            if (await ReadLinkAsync(profile) is not { } link) return null;
            if (link.Fingerprint is null || LanPairingCode.Origin(link.Address.AbsoluteUri) is null)
                return "Vuelve a vincular este perfil con el QR Wi-Fi del PC principal.";
            // Only this private origin uses the certificate fingerprint read from the PC's QR.
            using var transport = new SocketsHttpHandler
            {
                AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
                SslOptions = new() { RemoteCertificateValidationCallback = (_, cert, _, _) => LanPairingCode.Matches(cert, link.Fingerprint) }
            };
            using var pinned = new HttpClient(transport, disposeHandler: false) { Timeout = http.Timeout };
            var send = await local.ReadAsync(data => Read(data, profile), ct);
            var titles = send.Titles.ToDictionary(ToKey);
            var progress = send.History.Select(ToPosition).ToDictionary(row => row.Key);
            var beforeList = send.Baseline?.List.ToHashSet() ?? [];
            var beforeProgress = send.Baseline?.Progress.ToDictionary(row => row.Key) ?? [];
            var request = new LibrarySyncRequest(
                [.. titles.Keys.Union(beforeList).Where(key => titles.ContainsKey(key) != beforeList.Contains(key))
                    .Select(key => new SyncListChange(key, titles.ContainsKey(key)))],
                [.. progress.Keys.Union(beforeProgress.Keys).Where(key =>
                        !LibrarySyncRules.SamePosition(progress.GetValueOrDefault(key), beforeProgress.GetValueOrDefault(key)))
                    .Select(key => new SyncProgressChange(key.Title, key.Season, key.Episode, beforeProgress.GetValueOrDefault(key), progress.GetValueOrDefault(key)))]);
            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(link.Address, $"api/library-sync/{link.Profile}"));
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", link.Token);
            message.Content = JsonContent.Create(request);
            using var response = await pinned.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return "El PC rechazó el código de vinculación.";
            if (response.StatusCode == HttpStatusCode.Forbidden) return "El PC no autorizó esta conexión.";
            if (!response.IsSuccessStatusCode) return $"El PC respondió HTTP {(int)response.StatusCode}. Se conservaron tus cambios.";
            var received = await response.Content.ReadFromJsonAsync<LibrarySyncSnapshot>(cancellationToken: ct);
            if (received?.Profile != link.Profile) return "El servidor respondió para otro perfil.";
            await local.ChangeAsync(data => Merge(data, profile, send, received));
            return "Biblioteca sincronizada.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException or InvalidOperationException)
        { return "Sin conexión con el PC o respuesta inválida. Tus cambios siguen en el iPhone."; }
        finally { gate.Release(); }
    }

    private static Capture Read(LocalData data, int profile) => new(
        data.Lists.GetValueOrDefault(profile)?.ToArray() ?? [],
        data.History.GetValueOrDefault(profile)?.ToArray() ?? [], data.SyncBaseline.GetValueOrDefault(profile));

    private static void Merge(LocalData data, int profile, Capture sent, LibrarySyncSnapshot received)
    {
        var now = Read(data, profile);
        var currentList = now.Titles.ToDictionary(ToKey);
        var sentList = sent.Titles.Select(ToKey).ToHashSet();
        var nextList = received.List.ToHashSet();
        foreach (var key in currentList.Keys.Union(sentList).Where(key => currentList.ContainsKey(key) != sentList.Contains(key)))
            if (currentList.ContainsKey(key)) nextList.Add(key); else nextList.Remove(key);
        var names = now.History.Select(item => item.Title).Concat(now.Titles).DistinctBy(ToKey).ToDictionary(ToKey);
        LocalTitle Name(SyncTitle title) => names.GetValueOrDefault(title) ??
            new(title.Type, title.TmdbId, $"{(title.Type == "tv" ? "Serie" : "Película")} #{title.TmdbId}", null);
        data.Lists[profile] = [.. nextList.Select(Name)];
        var sentProgress = sent.History.Select(ToPosition).ToDictionary(item => item.Key);
        var currentProgress = now.History.Select(ToPosition).ToDictionary(item => item.Key);
        var nextProgress = received.Progress.ToDictionary(item => item.Key);
        foreach (var key in currentProgress.Keys.Union(sentProgress.Keys))
        {
            var before = sentProgress.GetValueOrDefault(key);
            var after = currentProgress.GetValueOrDefault(key);
            var merged = LibrarySyncRules.Resolve(nextProgress.GetValueOrDefault(key), before, after);
            if (merged is null) nextProgress.Remove(key); else nextProgress[key] = merged;
        }
        data.History[profile] = [.. nextProgress.Values.Where(row => row.Watched || row.Percent > 0)
            .OrderByDescending(row => row.UpdatedAt).Select(row => new LocalPlayback(Name(row.Title),
                row.Title.Type == "tv" ? row.Season : null, row.Title.Type == "tv" ? row.Episode : null,
                row.Seconds ?? 0, row.Watched ? 100 : row.Percent, row.UpdatedAt, row.Duration, row.Hidden))];
        data.SyncBaseline[profile] = received with { Progress = [.. received.Progress.Where(row => row.Watched || row.Percent > 0)] };
        var i = data.Profiles.FindIndex(item => item.Id == profile);
        if (i >= 0 && PlaybackLanguage.IsPreference(received.PreferredLanguage))
            data.Profiles[i] = data.Profiles[i] with { PreferredPlaybackLanguage = received.PreferredLanguage };
    }

    private static SyncTitle ToKey(LocalTitle title) => new(title.Type, title.Id);
    private static SyncPosition ToPosition(LocalPlayback row) => new(ToKey(row.Title),
        row.Season ?? 0, row.Episode ?? 0, row.Percent >= 100, row.Percent, row.Seconds == 0 ? null : row.Seconds,
        row.DurationSeconds, row.HiddenFromContinue, row.Date);
}
