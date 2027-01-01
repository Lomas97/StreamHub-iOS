using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;

namespace StreamHub.Services;

/// <summary>
/// «PC principal» en la wifi de casa: el principal se anuncia (UDP 5077) con su huella y los demás PCs y los móviles lo
/// encuentran solos y piden sus perfiles (<c>/api/red/unirse</c>), sin archivos ni QR. Si el principal cambia de IP,
/// se le vuelve a encontrar por su huella. Lo comparten el servidor (web/escritorio) y el móvil.
/// </summary>
internal static class MainPcNetwork
{
    internal const string JoinRoute = "/api/red/unirse";
    internal const int DiscoveryPort = 5077;

    internal sealed record MainPc(string Name, Uri Address, string Fingerprint);
    internal sealed record JoinedProfile(string Id, string Name, string Pairing);
    internal sealed record JoinRequest(string Dispositivo, string? Nombre);
    internal sealed record JoinResponse(string Nombre, JoinedProfile[] Perfiles);

    /// <summary>Busca el PC principal en la red local (difusión y, por si el router o iOS la bloquean, cada dirección de la red).</summary>
    internal static async Task<IReadOnlyList<MainPc>> FindAsync(IEnumerable<IPAddress>? hints, CancellationToken ct)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        // Windows: un «puerto inalcanzable» de otra dirección cortaría la escucha (WSAECONNRESET); se desactiva.
        if (OperatingSystem.IsWindows()) udp.Client.IOControl(unchecked((int)0x9800000C), [0, 0, 0, 0], null);
        var question = "STREAMHUB?"u8.ToArray();
        var targets = new HashSet<IPAddress>();
        foreach (var hint in hints ?? []) if (LanPairingCode.IsPrivate(hint)) targets.Add(hint);
        try
        {
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up ||
                    nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (!LanPairingCode.IsPrivate(unicast.Address)) continue;
                    var b = unicast.Address.GetAddressBytes();
                    for (var host = 1; host < 255; host++) targets.Add(new IPAddress([b[0], b[1], b[2], (byte)host]));
                }
            }
        }
        catch (Exception ex) when (ex is System.Net.NetworkInformation.NetworkInformationException or PlatformNotSupportedException) { }
        foreach (var target in targets.Append(IPAddress.Broadcast))
        {
            try { await udp.SendAsync(question, new IPEndPoint(target, DiscoveryPort), ct); }
            catch (SocketException) { }
        }
        var found = new Dictionary<string, MainPc>(StringComparer.OrdinalIgnoreCase);
        using var window = CancellationTokenSource.CreateLinkedTokenSource(ct);
        window.CancelAfter(TimeSpan.FromSeconds(2.5));
        try
        {
            while (true)
            {
                UdpReceiveResult received;
                try { received = await udp.ReceiveAsync(window.Token); }
                catch (SocketException) { continue; }
                try
                {
                    using var json = JsonDocument.Parse(received.Buffer);
                    var root = json.RootElement;
                    if (!root.TryGetProperty("principal", out var main) || main.ValueKind != JsonValueKind.True ||
                        !root.TryGetProperty("huella", out var print) || print.GetString() is not { } fingerprint ||
                        !LanPairingCode.IsHex(fingerprint, 64) ||
                        !root.TryGetProperty("puerto", out var p) || !p.TryGetInt32(out var port)) continue;
                    var ip = received.RemoteEndPoint.Address;
                    if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
                    if (LanPairingCode.Origin($"https://{ip}:{port}/") is not { } address) continue;
                    var name = root.TryGetProperty("nombre", out var n) ? n.GetString() ?? "PC" : "PC";
                    found.TryAdd(fingerprint, new(name.Length > 40 ? name[..40] : name, address, fingerprint.ToLowerInvariant()));
                }
                catch (JsonException) { }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        return [.. found.Values];
    }

    /// <summary>Pide al principal los perfiles (cada uno con su vínculo de biblioteca para este aparato).</summary>
    internal static async Task<JoinResponse?> JoinAsync(MainPc main, string device, string? name, CancellationToken ct)
    {
        try
        {
            using var client = LibrarySyncTransport.Create(main.Fingerprint, TimeSpan.FromSeconds(8));
            // Con longitud conocida (JsonContent va por trozos y el principal pide Content-Length).
            using var body = new StringContent(JsonSerializer.Serialize(new JoinRequest(device, name), JsonSerializerOptions.Web),
                System.Text.Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri(main.Address, JoinRoute.TrimStart('/')), body, ct);
            if (!response.IsSuccessStatusCode) return null;
            var answer = await response.Content.ReadFromJsonAsync<JoinResponse>(ct);
            if (answer?.Perfiles is null) return null;
            return answer with
            {
                Perfiles = [.. answer.Perfiles.Where(item => LanPairingCode.TryParse(item.Pairing, out var code) &&
                    code!.Address == main.Address && code.Fingerprint == main.Fingerprint && code.Credential.StartsWith(item.Id + ".", StringComparison.Ordinal))]
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException && !ct.IsCancellationRequested)
        { return null; }
    }

    /// <summary>Elige el principal: el que ya tiene vínculos (por su huella) o, si no, el único que haya.</summary>
    internal static MainPc? Choose(IReadOnlyList<MainPc> found, IEnumerable<string?> linkedFingerprints)
    {
        var known = linkedFingerprints.OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return found.FirstOrDefault(item => known.Contains(item.Fingerprint)) ?? (found.Count == 1 ? found[0] : found.OrderBy(item => item.Name).FirstOrDefault());
    }
}
