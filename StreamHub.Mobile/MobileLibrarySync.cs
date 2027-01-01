using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using StreamHub.Services;

namespace StreamHub.Mobile;

internal sealed class MobileLibrarySync(HttpClient http, LocalState local, IDeviceSecrets secrets)
{
    internal sealed record Result(string Message, bool Succeeded = false, string? Address = null);

    private readonly Func<string, TimeSpan, HttpClient> createTransport = LibrarySyncTransport.Create;

    internal MobileLibrarySync(HttpClient http, LocalState local, IDeviceSecrets secrets,
        Func<string, TimeSpan, HttpClient> createTransport) : this(http, local, secrets)
    {
        this.createTransport = createTransport;
    }

    private readonly SemaphoreSlim gate = new(1);
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private sealed record Link(Uri Address, string Profile, string Token, string? Fingerprint = null);
    private sealed record Capture(LocalTitle[] Titles, LocalTitle[] Favorites, SyncCollection[] Collections,
        LocalPlayback[] History, LocalProfile? Profile, LibrarySyncSnapshot? Baseline, LocalSyncName? SyncName,
        LocalExperience? Experience, SyncPlaybackSession[] Sessions, SyncSeriesFollow[] SeriesFollows);
    private static string Key(int profile) => $"StreamHub:Sync:{profile}";
    // StreamHub TV (la app de la tele): un vínculo aparte, para que el del PC principal siga igual.
    private static string TeleKey(int profile) => $"StreamHub:Tele:{profile}";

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
            await FinishLinkChangeAsync(profile, previous);
            var changedHost = previous?.Profile != id ||
                !string.Equals(previous.Fingerprint, code.Fingerprint, StringComparison.OrdinalIgnoreCase);
            var next = new Link(code.Address, id, token, code.Fingerprint);
            if (changedHost)
            {
                if (!await local.ApplySyncAsync(profile, data =>
                        data.PendingSyncTargets[profile] = new(id, code.Fingerprint)))
                    throw new InvalidOperationException("El perfil no está disponible para vincularse.");
            }
            await secrets.WriteAsync(Key(profile), JsonSerializer.Serialize(next));
            remoteLink = null;
            if (changedHost) await FinishLinkChangeAsync(profile, next);
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Busca el «PC principal» en la wifi y vincula sus perfiles con los de este móvil (el ya vinculado, el del mismo nombre,
    /// el «Perfil» de partida o uno nuevo), sin QR ni códigos. Si el principal cambia de IP, el vínculo se actualiza.
    /// Los perfiles vinculados a mano con otro PC no se tocan. Devuelve cuántos vínculos ha cambiado.
    /// </summary>
    internal async Task<int> AutoJoinAsync(CancellationToken ct)
    {
        var profiles = await local.ReadAsync(data => data.Profiles.Select(p => (p.Id, p.Name)).ToArray(), ct);
        var links = new Dictionary<int, Link>();
        foreach (var (id, _) in profiles)
            if (await ReadLinkAsync(id) is { } stored) links[id] = stored;
        var hints = links.Values.Select(link => IPAddress.TryParse(link.Address.Host, out var ip) ? ip : null).OfType<IPAddress>();
        var found = await MainPcNetwork.FindAsync(hints, ct);
        if (MainPcNetwork.Choose(found, links.Values.Select(link => link.Fingerprint)) is not { } main) return 0;
        var device = await secrets.ReadAsync("StreamHub:Red:Dispositivo");
        if (device is not { Length: 64 } || !device.All(Uri.IsHexDigit))
        {
            device = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            await secrets.WriteAsync("StreamHub:Red:Dispositivo", device);
        }
        if (await MainPcNetwork.JoinAsync(main, device, null, ct) is not { } joined) return 0;
        var changed = 0;
        var used = new HashSet<int>();
        foreach (var remote in joined.Perfiles)
        {
            if (!LanPairingCode.TryParse(remote.Pairing, out var code)) continue;
            bool Free(int id) => !used.Contains(id) && !links.ContainsKey(id);
            var target = links.FirstOrDefault(item => item.Value.Profile == remote.Id &&
                string.Equals(item.Value.Fingerprint, main.Fingerprint, StringComparison.OrdinalIgnoreCase)).Key;
            if (target == 0) target = profiles.FirstOrDefault(p => Free(p.Id) &&
                string.Equals(p.Name.Trim(), remote.Name.Trim(), StringComparison.CurrentCultureIgnoreCase)).Id;
            if (target == 0 && profiles.FirstOrDefault(p => Free(p.Id) && p.Name == "Perfil").Id is > 0 and var starter)
            {
                target = starter;
                await local.ChangeAsync(data =>
                {
                    var index = data.Profiles.FindIndex(p => p.Id == starter);
                    if (index >= 0) data.Profiles[index] = data.Profiles[index] with { Name = remote.Name };
                });
            }
            if (target == 0)
            {
                await local.ChangeAsync(data =>
                {
                    target = data.Profiles.Max(p => p.Id) + 1;
                    data.Profiles.Add(new(target, remote.Name));
                });
                profiles = [.. profiles, (target, remote.Name)];
            }
            used.Add(target);
            if (links.TryGetValue(target, out var link))
            {
                if (!string.Equals(link.Fingerprint, main.Fingerprint, StringComparison.OrdinalIgnoreCase)) continue;
                if (link.Address == code!.Address && link.Profile == remote.Id && code.Credential == $"{link.Profile}.{link.Token}") continue;
            }
            await ConfigureAsync(target, remote.Pairing);
            changed++;
        }
        return changed;
    }

    public async Task DisconnectAsync(int profile)
    {
        await gate.WaitAsync();
        try
        {
            await FinishLinkChangeAsync(profile, await ReadLinkAsync(profile));
            await local.ApplySyncAsync(profile, data => data.PendingSyncTargets[profile] = null);
            await secrets.WriteAsync(Key(profile), "");
            remoteLink = null;
            await FinishLinkChangeAsync(profile, null);
        }
        finally { gate.Release(); }
    }

    private static void ClearBaseline(LocalData data, int profile)
    {
        data.SyncBaseline.Remove(profile);
        data.SyncNames.Remove(profile);
    }

    private async Task FinishLinkChangeAsync(int profile, Link? stored, CancellationToken ct = default)
    {
        if (!await local.ReadAsync(data => data.PendingSyncTargets.ContainsKey(profile), ct)) return;
        await local.ApplySyncAsync(profile, data =>
        {
            if (!data.PendingSyncTargets.Remove(profile, out var pending)) return;
            if (pending is null ? stored is null : stored?.Profile == pending.Profile &&
                string.Equals(stored.Fingerprint, pending.Fingerprint, StringComparison.OrdinalIgnoreCase))
                ClearBaseline(data, profile);
        }, ct);
    }

    internal sealed record Device(string Name, string Host, int Port, bool Linked);

    /// <summary>Pide al PC vinculado que abra este título (el escritorio lo recoge en unos segundos).</summary>
    internal async Task<Result> LaunchAsync(int profile, string type, int id, int season, int episode, CancellationToken ct,
        string? server = null, string? language = null)
    {
        var link = await ReadLinkAsync(profile);
        if (link?.Fingerprint is null || LanPairingCode.Origin(link.Address.AbsoluteUri) is null)
            return new("Vincula este perfil con el QR del PC principal (Ajustes).");
        try
        {
            using var pinned = createTransport(link.Fingerprint, TimeSpan.FromSeconds(8));
            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(link.Address, $"api/lanzar/{link.Profile}"));
            message.Headers.Authorization = new("Bearer", link.Token);
            message.Content = JsonContent.Create(new { tipo = type, id, temporada = season, episodio = episode, servidor = server, idioma = language });
            using var response = await pinned.SendAsync(message, ct);
            if (response.StatusCode == HttpStatusCode.NoContent) return new("Enviado al PC.", true, link.Address.AbsoluteUri);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new("El PC rechazó el vínculo. Vuelve a vincularlo con su QR.");
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new("El PC no tiene activada la función. Actualiza StreamHub en el PC.");
            return new($"El PC respondió HTTP {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        { return new("No se pudo conectar con el PC. ¿Está encendido y en el mismo wifi?"); }
    }

    internal sealed record LaunchServer(string Id, string Nombre, string? Idioma);

    /// <summary>Los servidores que tiene el PC vinculado para ese tipo de título (vacío si no se llega al PC).</summary>
    internal async Task<IReadOnlyList<LaunchServer>> LaunchServersAsync(int profile, string type, CancellationToken ct)
    {
        try
        {
            if (await RemoteAccessAsync(profile) is not var (link, client)) return [];
            using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(link.Address, $"api/lanzar/{link.Profile}/servidores?tipo={(type == "tv" ? "tv" : "movie")}"));
            message.Headers.Authorization = new("Bearer", link.Token);
            using var response = await client.SendAsync(message, ct);
            return response.StatusCode == HttpStatusCode.OK
                ? await response.Content.ReadFromJsonAsync<LaunchServer[]>(Json, ct) ?? [] : [];
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        { if (ct.IsCancellationRequested) throw; return []; }
    }

    // ---- Mando a distancia: qué se reproduce en el PC vinculado y órdenes (pausa, ±10 s, servidor, ratón…) ----

    internal sealed record RemoteServer(string Valor, string Etiqueta, string? Grupo, bool Actual);
    internal sealed record RemoteOption(string Valor, string Etiqueta, bool Actual);
    // Subtítulos del PC: los de StreamHub (idioma y versión, se descargan y se ponen solos) y las pistas del reproductor.
    internal sealed record RemoteSubtitles(string? Idioma = null, RemoteOption[]? Versiones = null, RemoteOption[]? Pistas = null,
        bool Activos = true, bool Propios = false);
    internal sealed record RemoteState(string Titulo, string? Detalle, string Tipo, bool Pausado, double Tiempo, double Duracion,
        bool Siguiente, RemoteServer[]? Servidores, bool Completa = false, bool Verificacion = false, RemoteSubtitles? Subtitulos = null,
        RemoteOption[]? Audios = null, bool Reto = false);

    private readonly Dictionary<string, HttpClient> remoteClients = [];
    private (int Profile, Link? Link, DateTime At)? remoteLink;
    private (int Profile, Link? Link, DateTime At)? teleLink;
    private readonly object remoteGate = new();

    /// <summary>True si el mando está ahora con la tele (StreamHub TV) y no con el PC principal.</summary>
    internal bool RemoteOnTele { get; private set; }

    private async Task<(Link Link, HttpClient Client)?> RemoteAccessAsync(int profile) => await RemoteAccessAsync(profile, RemoteOnTele);

    private async Task<(Link Link, HttpClient Client)?> RemoteAccessAsync(int profile, bool tele)
    {
        Link? link;
        var cache = tele ? teleLink : remoteLink;
        if (cache is { } cached && cached.Profile == profile && DateTime.UtcNow - cached.At < TimeSpan.FromSeconds(30)) link = cached.Link;
        else
        {
            link = tele ? await ReadTeleLinkAsync(profile) : await ReadLinkAsync(profile);
            if (tele) teleLink = (profile, link, DateTime.UtcNow);
            else remoteLink = (profile, link, DateTime.UtcNow);
        }
        if (link?.Fingerprint is null || LanPairingCode.Origin(link.Address.AbsoluteUri) is null) return null;
        var key = link.Address.AbsoluteUri + "|" + link.Fingerprint;
        lock (remoteGate)
        {
            if (!remoteClients.TryGetValue(key, out var client))
            {
                if (remoteClients.Count >= 4)
                {
                    foreach (var old in remoteClients.Values) old.Dispose();
                    remoteClients.Clear();
                }
                remoteClients[key] = client = createTransport(link.Fingerprint, TimeSpan.FromSeconds(4));
            }
            return (link, client);
        }
    }

    private async Task<Link?> ReadTeleLinkAsync(int profile)
    {
        var value = await secrets.ReadAsync(TeleKey(profile));
        return string.IsNullOrEmpty(value) ? null : JsonSerializer.Deserialize<Link>(value);
    }

    public async Task<string?> TeleAddressAsync(int profile) => (await ReadTeleLinkAsync(profile))?.Address.AbsoluteUri;

    /// <summary>Vincula este perfil con StreamHub TV (QR de Ajustes de la tele). El PC principal no cambia.</summary>
    internal async Task<Result> ConfigureTeleAsync(int profile, string pairing)
    {
        if (!LanPairingCode.TryParse(pairing, out var code) || code!.Credential.Split('.') is not [var id, var token])
            return new("Escanea el QR que muestra la tele en Ajustes > StreamHub TV.");
        var link = new Link(code.Address, id, token, code.Fingerprint);
        try
        {
            using var pinned = createTransport(code.Fingerprint, TimeSpan.FromSeconds(8));
            using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(link.Address, $"api/tele/{id}/info"));
            message.Headers.Authorization = new("Bearer", token);
            using var response = await pinned.SendAsync(message);
            if (response.StatusCode == HttpStatusCode.NotFound) return new("Ese QR es del PC principal: vincúlalo arriba, en «PC principal».");
            if (response.StatusCode != HttpStatusCode.OK) return new("La tele rechazó el código. Abre de nuevo su QR y vuelve a escanearlo.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        { return new("No se pudo conectar con la tele. ¿Está StreamHub TV abierto y en el mismo wifi?"); }
        await secrets.WriteAsync(TeleKey(profile), JsonSerializer.Serialize(link));
        teleLink = null;
        return new("Tele vinculada. Ya puedes usar el móvil de mando cuando la tele reproduzca algo.", true, link.Address.AbsoluteUri);
    }

    /// <summary>Pide a StreamHub TV que abra y reproduzca este título.</summary>
    internal async Task<Result> LaunchTeleAsync(int profile, string type, int id, int season, int episode, CancellationToken ct)
    {
        try
        {
            if (await RemoteAccessAsync(profile, tele: true) is not var (link, client)) return new("Vincula primero la tele (Ajustes > StreamHub TV).");
            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(link.Address, $"api/lanzar/{link.Profile}"));
            message.Headers.Authorization = new("Bearer", link.Token);
            message.Content = JsonContent.Create(new { tipo = type, id, temporada = season, episodio = episode });
            using var response = await client.SendAsync(message, ct);
            if (response.StatusCode == HttpStatusCode.NoContent) return new("Enviado a la tele.", true);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new("La tele rechazó el vínculo. Vuelve a vincularla con su QR.");
            return new($"La tele respondió HTTP {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        { return new("No se pudo conectar con la tele. ¿Está StreamHub TV abierto y en el mismo wifi?"); }
    }

    internal async Task DisconnectTeleAsync(int profile)
    {
        await secrets.WriteAsync(TeleKey(profile), "");
        teleLink = null;
        RemoteOnTele = false;
    }

    /// <summary>Envía a la tele el QR del PC principal para que comparta la biblioteca de este perfil.</summary>
    internal async Task<Result> ShareLibraryWithTeleAsync(int profile, string pairing)
    {
        if (!LanPairingCode.TryParse(pairing, out _)) return new("Escanea el QR del perfil que muestra el PC principal.");
        try
        {
            if (await RemoteAccessAsync(profile, tele: true) is not var (link, client)) return new("Vincula primero la tele.");
            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(link.Address, $"api/tele/{link.Profile}/biblioteca"));
            message.Headers.Authorization = new("Bearer", link.Token);
            message.Content = JsonContent.Create(new { codigo = pairing });
            using var response = await client.SendAsync(message);
            return response.StatusCode == HttpStatusCode.NoContent
                ? new("La tele ya comparte la biblioteca de este perfil con el PC.", true)
                : new("La tele no aceptó el código del PC. Genera uno nuevo en el PC y vuelve a escanearlo.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        { return new("No se pudo conectar con la tele. ¿Está StreamHub TV abierto y en el mismo wifi?"); }
    }

    /// <summary>Lo que se reproduce ahora en el PC vinculado, o null si no hay nada (o no se llega al PC).</summary>
    internal async Task<RemoteState?> RemoteStateAsync(int profile, CancellationToken ct)
    {
        // Primero el PC principal (como siempre); si no reproduce nada y hay una tele vinculada, la tele.
        var state = await RemoteStateAsync(profile, false, ct);
        if (state is not null) { RemoteOnTele = false; return state; }
        state = await RemoteStateAsync(profile, true, ct);
        RemoteOnTele = state is not null;
        return state;
    }

    private async Task<RemoteState?> RemoteStateAsync(int profile, bool tele, CancellationToken ct)
    {
        try
        {
            if (await RemoteAccessAsync(profile, tele) is not var (link, client)) return null;
            using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(link.Address, $"api/mando/{link.Profile}/estado"));
            message.Headers.Authorization = new("Bearer", link.Token);
            using var response = await client.SendAsync(message, ct);
            return response.StatusCode == HttpStatusCode.OK
                ? await response.Content.ReadFromJsonAsync<RemoteState>(Json, ct) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        { if (ct.IsCancellationRequested) throw; return null; }
    }

    /// <summary>«Ver el PC»: la imagen de la ventana de StreamHub del PC (JPEG), o null si aún no hay una reciente.</summary>
    internal async Task<byte[]?> RemoteScreenAsync(int profile, CancellationToken ct)
    {
        try
        {
            if (await RemoteAccessAsync(profile) is not var (link, client)) return null;
            using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(link.Address, $"api/mando/{link.Profile}/pantalla"));
            message.Headers.Authorization = new("Bearer", link.Token);
            using var response = await client.SendAsync(message, ct);
            return response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentType?.MediaType == "image/jpeg"
                ? await response.Content.ReadAsByteArrayAsync(ct) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        { if (ct.IsCancellationRequested) throw; return null; }
    }

    /// <summary>Clic en el PC en el punto tocado de la imagen (fracciones 0…1).</summary>
    /// <summary>«No soy un robot»: el PC hace el clic en la casilla. Devuelve «hecho», «sin-casilla», «sin-respuesta» o null (sin conexión).</summary>
    internal async Task<string?> RemoteCheckboxAsync(int profile, CancellationToken ct)
    {
        try
        {
            if (await RemoteAccessAsync(profile) is not var (link, client)) return null;
            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(link.Address, $"api/mando/{link.Profile}/casilla"));
            message.Headers.Authorization = new("Bearer", link.Token);
            using var response = await client.SendAsync(message, ct);
            if (response.StatusCode != HttpStatusCode.OK) return null;
            using var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return body.RootElement.TryGetProperty("resultado", out var value) ? value.GetString() : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        { if (ct.IsCancellationRequested) throw; return null; }
    }

    internal async Task<bool> RemoteClickAsync(int profile, double x, double y, CancellationToken ct)
    {
        try
        {
            if (await RemoteAccessAsync(profile) is not var (link, client)) return false;
            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(link.Address, $"api/mando/{link.Profile}/clic"));
            message.Headers.Authorization = new("Bearer", link.Token);
            message.Content = JsonContent.Create(new { x, y });
            using var response = await client.SendAsync(message, ct);
            return response.StatusCode == HttpStatusCode.NoContent;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        { if (ct.IsCancellationRequested) throw; return false; }
    }

    /// <summary>Envía una orden al PC. False si no hay nada en reproducción o no se pudo llegar.</summary>
    internal async Task<bool> RemoteCommandAsync(int profile, string action, string? value, double number, int dx, int dy, CancellationToken ct)
    {
        try
        {
            if (await RemoteAccessAsync(profile) is not var (link, client)) return false;
            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(link.Address, $"api/mando/{link.Profile}/orden"));
            message.Headers.Authorization = new("Bearer", link.Token);
            message.Content = JsonContent.Create(new { accion = action, valor = value, numero = number, dx, dy });
            using var response = await client.SendAsync(message, ct);
            return response.StatusCode == HttpStatusCode.NoContent;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        { if (ct.IsCancellationRequested) throw; return false; }
    }

    /// <summary>Busca StreamHub en el wifi (difusión UDP; solo se obtiene nombre y puerto) y marca el vinculado a este perfil.</summary>
    internal async Task<IReadOnlyList<Device>> DiscoverAsync(int profile, CancellationToken ct)
    {
        var link = await ReadLinkAsync(profile);
        var found = new Dictionary<string, Device>();
        using var udp = new System.Net.Sockets.UdpClient { EnableBroadcast = true };
        var question = System.Text.Encoding.ASCII.GetBytes("STREAMHUB?");
        // iOS exige un permiso especial para difundir (broadcast); por eso se pregunta a cada dirección de la red local, una a una.
        var targets = new HashSet<IPAddress> { IPAddress.Broadcast };
        if (link is not null && IPAddress.TryParse(link.Address.Host, out var linkedIp)) targets.Add(linkedIp);
        try
        {
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up ||
                    nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                    var b = unicast.Address.GetAddressBytes();
                    if (b[0] == 169) continue;
                    for (var host = 1; host < 255; host++) targets.Add(new IPAddress([b[0], b[1], b[2], (byte)host]));
                }
            }
        }
        catch (Exception) { }
        foreach (var target in targets.Where(t => !t.Equals(IPAddress.Broadcast)).Append(IPAddress.Broadcast))
        {
            try { await udp.SendAsync(question, new System.Net.IPEndPoint(target, 5077), ct); }
            catch (System.Net.Sockets.SocketException) { }
            catch (ObjectDisposedException) { break; }
        }
        using var window = CancellationTokenSource.CreateLinkedTokenSource(ct);
        window.CancelAfter(TimeSpan.FromSeconds(2.5));
        try
        {
            while (true)
            {
                var received = await udp.ReceiveAsync(window.Token);
                try
                {
                    using var json = JsonDocument.Parse(received.Buffer);
                    var root = json.RootElement;
                    if (!root.TryGetProperty("streamhub", out _)) continue;
                    var name = root.TryGetProperty("nombre", out var n) ? n.GetString() ?? "PC" : "PC";
                    var port = root.TryGetProperty("puerto", out var p) && p.TryGetInt32(out var value) ? value : 0;
                    var host = received.RemoteEndPoint.Address.ToString();
                    var linked = link is not null && (link.Address.Host == host ||
                        string.Equals(link.Address.Host, name, StringComparison.OrdinalIgnoreCase));
                    found[host] = new(name.Length > 40 ? name[..40] : name, host, port, linked);
                }
                catch (JsonException) { }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        // Si la difusión no llega (algunos routers la bloquean) pero hay un PC vinculado, se ofrece igualmente.
        if (link is not null && !found.Values.Any(d => d.Linked))
            found[link.Address.Host] = new(link.Address.Host, link.Address.Host, link.Address.Port, true);
        return [.. found.Values.OrderByDescending(d => d.Linked).ThenBy(d => d.Name)];
    }

    private (int Profile, Link Connection)? translator;
    internal bool CanTranslate(int profile) => translator?.Profile == profile;
    internal async Task<IReadOnlyList<SubtitleCue>> TranslateAsync(int profile, IReadOnlyList<SubtitleCue> cues, CancellationToken ct)
    {
        if (translator is not { } target || target.Profile != profile || target.Connection != await ReadLinkAsync(profile) ||
            target.Connection.Fingerprint is not { } pin || cues.Count == 0) return [];
        var link = target.Connection;
        using var client = createTransport(pin, TimeSpan.FromMinutes(3));
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(link.Address, $"api/library-sync/{link.Profile}"));
        message.Headers.Authorization = new("Bearer", link.Token);
        message.Headers.Add("X-Subtitle-Translation", "en-es");
        message.Content = JsonContent.Create(cues.Select(c => c.Text));
        using var result = await client.SendAsync(message, ct);
        if (!result.IsSuccessStatusCode) return [];
        var lines = await result.Content.ReadFromJsonAsync<string[]>(cancellationToken: ct);
        if (lines is null || lines.Length != cues.Count || lines.Any(string.IsNullOrWhiteSpace)) return [];
        return cues.Select((c, i) => c with { Text = lines[i] }).ToArray();
    }

    /// <summary>
    /// Velocidad y desfase de estos subtítulos en el vídeo directo que se reproduce: lo calcula el PC vinculado escuchando la voz
    /// (ffmpeg + whisper). Null sin PC vinculado, sin ffmpeg en el PC o sin un encaje claro.
    /// </summary>
    internal async Task<(double Rate, double Shift)?> SyncSpeechAsync(int profile, Uri video, string? referer, IReadOnlyList<SubtitleCue> cues, CancellationToken ct)
    {
        if (cues.Count < 40 || await ReadLinkAsync(profile) is not { Fingerprint: { } pin } link || link.Address is null) return null;
        using var client = createTransport(pin, TimeSpan.FromMinutes(12));
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(link.Address, $"api/library-sync/{link.Profile}"));
        message.Headers.Authorization = new("Bearer", link.Token);
        message.Headers.Add("X-Subtitle-Sync", "voz");
        message.Content = JsonContent.Create(new
        {
            url = video.AbsoluteUri, referer,
            cues = cues.Take(8000).Select(c => new[] { Math.Round(c.Start, 2), Math.Round(c.End, 2) })
        });
        using var result = await client.SendAsync(message, ct);
        if (result.StatusCode != System.Net.HttpStatusCode.OK) return null;
        using var json = JsonDocument.Parse(await result.Content.ReadAsStringAsync(ct));
        return json.RootElement.TryGetProperty("rate", out var rate) && rate.TryGetDouble(out var r) && r is > 0.9 and < 1.1 &&
            json.RootElement.TryGetProperty("shift", out var shift) && shift.TryGetDouble(out var sh) && Math.Abs(sh) <= 120
            ? (r, sh) : null;
    }

    private (int Profile, Link Connection, string Revision)? lastSync;

    private TaskCompletionSource resumed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>La app vuelve al primer plano: corta la espera y sincroniza ya (también tras un fallo).</summary>
    internal void Wake() => Interlocked.Exchange(ref resumed, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    internal async Task WaitAsync(int profile, TimeSpan delay, CancellationToken ct)
    {
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var tasks = new List<Task> { Task.Delay(delay, wake.Token), local.LocalChange.WaitAsync(wake.Token), resumed.Task.WaitAsync(wake.Token) };
        // En espera tras un fallo no se escucha al PC (fallaría al instante y el bucle no esperaría).
        if (delay <= TimeSpan.FromSeconds(25) && lastSync is { } last && last.Profile == profile && last.Connection.Fingerprint is { } pin)
            tasks.Add(LibrarySyncTransport.WaitAsync(last.Connection.Address, last.Connection.Profile,
                last.Connection.Token, pin, last.Revision, wake.Token));
        await Task.WhenAny(tasks);
        wake.Cancel();
        try { await Task.WhenAll(tasks); } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        await Task.Delay(350, ct);
    }

    public async Task<Result?> SyncAsync(int profile, CancellationToken ct)
    {
        if (!await gate.WaitAsync(0, ct)) return null;
        lastSync = null;
        string? address = null;
        try
        {
            var link = await ReadLinkAsync(profile);
            await FinishLinkChangeAsync(profile, link, ct);
            if (link is null) return null;
            address = link.Address?.AbsoluteUri;
            if (address is null || link.Fingerprint is null || LanPairingCode.Origin(address) is null)
                return new("Vuelve a vincular este perfil con el QR Wi-Fi del PC principal.", Address: address);
            // Only this private origin uses the certificate fingerprint read from the PC's QR.
            using var pinned = createTransport(link.Fingerprint, http.Timeout);
            var send = await local.ReadAsync(data => Read(data, profile), ct);
            if (send.Profile is null) return null;
            var outgoing = Snapshot(send, link.Profile);
            if (send.Baseline?.ProfileDetails is { } remote && outgoing.ProfileDetails is { } details &&
                send.SyncName?.LocalName == details.Name)
                outgoing = outgoing with { ProfileDetails = details with { Name = remote.Name } };
            var request = LibrarySyncRules.LimitSessionExchange(LibrarySyncRules.Changes(send.Baseline, outgoing), send.Baseline);
            using var message = LibrarySyncTransport.Request(link.Address!, link.Profile, link.Token, request);
            using var response = await pinned.SendAsync(message, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return new("El PC rechazó el código de vinculación.", Address: address);
            if (response.StatusCode == HttpStatusCode.Forbidden) return new("El PC no autorizó esta conexión.", Address: address);
            if (!response.IsSuccessStatusCode) return new($"El PC respondió HTTP {(int)response.StatusCode}. Se conservaron tus cambios.", Address: address);
            translator = response.Headers.TryGetValues("X-Subtitle-Available", out var langs) &&
                langs.Contains("en-es") ? (profile, link) : null;
            if (LibrarySyncTransport.Revision(response) is { } revision) lastSync = (profile, link, revision);
            var received = await response.Content.ReadFromJsonAsync<LibrarySyncSnapshot>(cancellationToken: ct);
            if (!LibrarySyncTransport.ValidSnapshot(received, link.Profile) ||
                LibrarySyncRules.RestoreConfirmedAvatar(received!, outgoing.Avatar) is not { } confirmed)
                return new("El servidor devolvió una biblioteca inválida.", Address: address);
            try
            {
                if (!await local.ApplySyncAsync(profile, data => Merge(data, profile, send, request, confirmed), ct))
                    return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new("No se pudo guardar la biblioteca sincronizada en este dispositivo. Tus cambios siguen pendientes.", Address: address);
            }
            return new("Biblioteca sincronizada.", Succeeded: true, Address: address);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException or InvalidOperationException)
        { return new("Sin conexión con el PC o respuesta inválida. Tus cambios siguen en este dispositivo.", Address: address); }
        finally { gate.Release(); }
    }

    private static Capture Read(LocalData data, int profile) => new(
        data.Lists.GetValueOrDefault(profile)?.ToArray() ?? [],
        data.Favorites.GetValueOrDefault(profile)?.ToArray() ?? [],
        [.. (data.Collections.GetValueOrDefault(profile) ?? []).Select(list =>
            new SyncCollection(list.SyncId!, list.Name, list.Description ?? "", [.. list.Items.Select(ToKey)]))],
        data.History.GetValueOrDefault(profile)?.ToArray() ?? [],
        data.Profiles.Find(item => item.Id == profile), data.SyncBaseline.GetValueOrDefault(profile),
        data.SyncNames.GetValueOrDefault(profile), ReadExperience(data, profile),
        [.. (data.PlaybackSessions.GetValueOrDefault(profile)?.Values.AsEnumerable() ?? []).Where(item => item.Valid)],
        [.. (data.SeriesFollows.GetValueOrDefault(profile) ?? []).Select(item => new SyncSeriesFollow(item.Key, item.Value))]);

    private static void Merge(LocalData data, int profile, Capture sent, LibrarySyncRequest request, LibrarySyncSnapshot received)
    {
        received = LibrarySyncRules.ConfirmSessionPage(received, sent.Baseline);
        var now = Read(data, profile);
        var merged = LibrarySyncRules.Rebase(Snapshot(sent, received.Profile), Snapshot(now, received.Profile), received);
        var names = now.History.Select(item => item.Title).Concat(now.Titles).Concat(now.Favorites)
            .Concat((data.Collections.GetValueOrDefault(profile) ?? []).SelectMany(list => list.Items)).DistinctBy(ToKey).ToDictionary(ToKey);
        LocalTitle Name(SyncTitle title) => names.GetValueOrDefault(title) ??
            new(title.Type, title.TmdbId, $"{(title.Type == "tv" ? "Serie" : "Película")} #{title.TmdbId}", null);
        data.Lists[profile] = [.. merged.List.Select(Name)];
        if (merged.Favorites is { } favorites)
            data.Favorites[profile] = [.. now.Favorites.Where(title => !ToKey(title).Valid), .. favorites.Select(Name)];
        if (merged.Collections is { } collections)
            data.Collections[profile] = [.. collections.Select(list =>
                new LocalCollection(list.Name, list.Description, [.. list.Items.Select(Name)], list.Id))];
        data.History[profile] = [.. merged.Progress
            .OrderByDescending(row => row.UpdatedAt).Select(row => new LocalPlayback(Name(row.Title),
                row.Title.Type == "tv" ? row.Season : null, row.Title.Type == "tv" ? row.Episode : null,
                row.Seconds ?? 0, row.Watched ? 100 : row.Percent, row.UpdatedAt, row.Duration, row.Hidden, row.ResetAt))];
        data.SyncBaseline[profile] = received;
        if (merged.SeriesFollows is { } follows)
            data.SeriesFollows[profile] = follows.ToDictionary(item => item.TmdbId, item => item.Following);
        if (merged.Sessions is { } sessions)
            data.PlaybackSessions[profile] = sessions.ToDictionary(item => item.Id);
        if (merged.Experience is { } experience)
        {
            data.Experience[profile] = (now.Experience ?? new()) with
            {
                Audio = experience.Audio, Subtitles = experience.Subtitles, SkipSegments = experience.SkipSegments,
                AutoNextSeconds = experience.AutoNextSeconds,
                Sections = [.. experience.Sections.Select(section => JsonSerializer.SerializeToElement(section, Json))]
            };
        }
        var i = data.Profiles.FindIndex(item => item.Id == profile);
        if (i >= 0)
        {
            var updated = data.Profiles[i] with { PreferredPlaybackLanguage = merged.PreferredLanguage };
            if (merged.ProfileDetails is { } details)
            {
                var name = details.Name;
                if (received.ProfileDetails is { } confirmed)
                {
                    var rejected = request.ProfileDetails is { } change &&
                        change.Before.Name != change.After.Name && change.After.Name != confirmed.Name;
                    var keep = rejected || (now.SyncName is { KeepLocalName: true } previous &&
                        previous.LocalName == updated.Name && now.Baseline?.ProfileDetails?.Name == confirmed.Name);
                    if (keep || data.Profiles.Any(other => other.Id != profile && other.Name == name))
                        name = updated.Name;
                    if (name != confirmed.Name)
                        data.SyncNames[profile] = new(name, keep);
                    else
                        data.SyncNames.Remove(profile);
                }
                updated = updated with { Name = name, Language = details.Language, Region = details.Region };
            }
            if (now.Profile is { } currentProfile && new SyncAvatar(currentProfile.Avatar).Valid &&
                merged.Avatar is { } avatar)
                updated = updated with { Avatar = avatar.Photo };
            data.Profiles[i] = updated;
        }
    }

    private static SyncTitle ToKey(LocalTitle title) => new(title.Type, title.Id);
    private static LibrarySyncSnapshot Snapshot(Capture capture, string profile)
    {
        var details = capture.Profile is { } local ? new SyncProfileDetails(local.Name, local.Language, local.Region) : null;
        var avatar = new SyncAvatar(capture.Profile?.Avatar);
        return new(profile, [.. capture.Titles.Select(ToKey)], [.. capture.History.Select(ToPosition)],
            capture.Profile?.PreferredPlaybackLanguage, [.. capture.Favorites.Where(title => ToKey(title).Valid).Select(ToKey)],
            capture.Collections, SupportsPlaybackLanguageChanges: true, ProfileDetails: details is { Valid: true } ? details : null,
            Avatar: avatar.Valid ? avatar : null, Experience: ExperienceForSync(capture.Experience), Sessions: capture.Sessions,
            SeriesFollows: capture.SeriesFollows);
    }

    private static LocalExperience? ReadExperience(LocalData data, int profile)
    {
        var stored = data.Experience.GetValueOrDefault(profile);
        return stored?.AutoNextSeconds is null && data.AutoNext.TryGetValue(profile, out var enabled)
            ? (stored ?? new()) with { AutoNextSeconds = enabled ? 5 : 0 }
            : stored;
    }

    private static SyncExperience? ExperienceForSync(LocalExperience? local)
    {
        if (local is null) return null;
        var experience = new SyncExperience(PlaybackLanguage.IsPreference(local.Audio) ? local.Audio : null,
            local.Subtitles is "off" or "es" or "en" or "fr" or "pt" ? local.Subtitles : null,
            local.SkipSegments, HomeSectionOrder.Read(local.Sections), local.AutoNextSeconds);
        return experience.Valid ? experience : null;
    }
    private static SyncPosition ToPosition(LocalPlayback row) => new(ToKey(row.Title),
        row.Season ?? 0, row.Episode ?? 0, row.Percent >= 100, row.Percent, row.Seconds == 0 ? null : row.Seconds,
        row.DurationSeconds, row.HiddenFromContinue, row.Date, row.LastReset);
}
