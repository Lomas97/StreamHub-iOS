using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.IO;
using System.Text;

namespace StreamHub.Services;

/// <summary>
/// «DNS seguro»: algunas operadoras (MásMóvil, Yoigo…) cortan las IP de Cloudflare de HDFull y otros. El DNS seguro de
/// xdp.es (el mismo que se pone en Chrome) devuelve IP que sí funcionan. Con el modo activo, las conexiones de StreamHub
/// y de sus visores buscan las direcciones en xdp.es antes que en el DNS del sistema. En «Automático» se activa solo si se
/// detecta el corte: HDFull no conecta con el DNS normal y sí con el de xdp.es.
/// </summary>
public static class SecureDns
{
    public enum Choice { Auto, On, Off }

    private const string ProbeHost = "hdfull.today";
    private static readonly TimeSpan Recheck = TimeSpan.FromMinutes(10);
    private static readonly Dictionary<string, (IPAddress[] Addresses, DateTime Until)> cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object gate = new();
    private static Task? detection;
    private static Timer? timer;
    private static volatile bool blocked;

    /// <summary>Archivo con la elección («auto», «si», «no»). Lo comparten el servidor y el escritorio del mismo usuario.</summary>
    public static string SettingsPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StreamHub", "dns-seguro.txt");

    /// <summary>Se ha detectado el corte de la operadora (solo cuenta en «Automático»).</summary>
    public static bool BlockDetected => blocked;

    /// <summary>Las conexiones usan ahora el DNS seguro.</summary>
    public static bool Active => Read() switch { Choice.On => true, Choice.Off => false, _ => blocked };

    /// <summary>Cambia entre activo e inactivo (detección o cambio en Ajustes).</summary>
    public static event Action? Changed;

    public static Choice Read()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return Choice.Auto;
            return File.ReadAllText(SettingsPath).Trim() switch { "si" => Choice.On, "no" => Choice.Off, _ => Choice.Auto };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Choice.Auto; }
    }

    public static void Write(Choice choice)
    {
        var before = Active;
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, choice switch { Choice.On => "si", Choice.Off => "no", _ => "auto" });
        lock (gate) { cache.Clear(); picked.Clear(); }
        if (choice == Choice.Auto) _ = DetectAsync();
        if (before != Active) Changed?.Invoke();
    }

    public static string Describe() => Read() switch
    {
        Choice.On => "Activado: StreamHub busca las direcciones en xdp.es.",
        Choice.Off => "Desactivado: se usa el DNS de este dispositivo.",
        _ => blocked
            ? "Automático: tu operadora corta HDFull y se está usando el DNS seguro de xdp.es."
            : "Automático: no se ha detectado ningún corte; se usa el DNS de este dispositivo."
    };

    /// <summary>Arranca la detección y la repite cada 10 minutos (los cortes van y vienen, p. ej. con el fútbol).</summary>
    public static void Start()
    {
        lock (gate)
        {
            if (timer is not null) return;
            timer = new Timer(_ => { if (Read() == Choice.Auto) _ = DetectAsync(); }, null, Recheck, Recheck);
        }
        _ = DetectAsync();
    }

    /// <summary>Espera a la primera detección (como mucho <paramref name="limit"/>) antes de decidir cómo abrir un visor.</summary>
    public static async Task WaitForDetectionAsync(TimeSpan limit)
    {
        Start();
        Task? pending;
        lock (gate) pending = detection;
        if (pending is not null) await Task.WhenAny(pending, Task.Delay(limit));
    }

    private static Task DetectAsync()
    {
        lock (gate)
        {
            if (detection is { IsCompleted: false }) return detection;
            return detection = Task.Run(async () =>
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var before = Active;
                try
                {
                    var local = await CuevanaHttpTransport.SystemAddressesAsync(ProbeHost, true, deadline.Token);
                    if (await CuevanaHttpTransport.FirstTrustedAsync(ProbeHost, local, deadline.Token) is not null)
                        blocked = false;
                    else
                    {
                        // Solo hay corte si otra dirección (xdp.es, IPv6 u otra IP de Cloudflare) sí conecta; si ninguna, la web está caída.
                        lock (gate) picked.Remove(ProbeHost);
                        blocked = (await PickAsync(ProbeHost, deadline.Token)).Found;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidDataException or SocketException)
                {
                    System.Diagnostics.Trace.TraceWarning("Detección del DNS seguro: {0}", ex.GetType().Name);
                }
                if (before != Active) Changed?.Invoke();
            });
        }
    }

    /// <summary>Direcciones de <paramref name="host"/> según xdp.es (IPv4 primero), con caché de cinco minutos.</summary>
    public static async Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var literal)) return [literal];
        lock (gate)
            if (cache.TryGetValue(host, out var hit) && hit.Until > DateTime.UtcNow) return hit.Addresses;
        try
        {
            var addresses = await QueryAsync(host, ct);
            lock (gate) cache[host] = (addresses, DateTime.UtcNow.AddMinutes(addresses.Length == 0 ? 1 : 5));
            return addresses;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException or OperationCanceledException or InvalidDataException)
        {
            return [];
        }
    }

    /// <summary>
    /// Direcciones para conectar a <paramref name="host"/>, con la que de verdad completa el saludo TLS en primer lugar.
    /// Las operadoras cortan IP concretas de Cloudflare y la conexión llega pero se corta en el saludo, así que no basta con
    /// la primera que conecte: se prueban las de xdp.es y las del sistema (IPv6 incluidas) y, si todas son de Cloudflare y
    /// ninguna va, IP de su grupo compartido (Cloudflare sirve cada web por su nombre). El certificado tiene que ser del
    /// propio <paramref name="host"/>, así que nunca se acaba en otra web.
    /// </summary>
    public static async Task<IPAddress[]> ConnectableAsync(string host, int port, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var literal)) return [literal];
        if (port != 443) return await ResolveAsync(host, ct);
        return (await PickAsync(host, ct)).Addresses;
    }

    private static readonly Dictionary<string, (IPAddress[] Addresses, bool Found, DateTime Until)> picked = new(StringComparer.OrdinalIgnoreCase);

    // Grupo compartido de Cloudflare (planes gratuitos): estas IP sirven cualquier web suya por el nombre (SNI).
    private static readonly IPAddress[] CloudflareShared =
        [IPAddress.Parse("104.21.0.1"), IPAddress.Parse("104.21.48.1"), IPAddress.Parse("104.21.80.1"), IPAddress.Parse("172.67.128.1")];

    private static async Task<(IPAddress[] Addresses, bool Found)> PickAsync(string host, CancellationToken ct)
    {
        lock (gate)
            if (picked.TryGetValue(host, out var hit) && hit.Until > DateTime.UtcNow) return (hit.Addresses, hit.Found);
        var secure = await ResolveAsync(host, ct);
        IPAddress[] system = [];
        try { system = await CuevanaHttpTransport.SystemAddressesAsync(host, true, ct); }
        catch (SocketException) { }
        var all = secure.Concat(system).Distinct().ToArray();
        var good = await CuevanaHttpTransport.FirstTrustedAsync(host, all, ct);
        if (good is null && all.Length > 0 && all.All(IsCloudflare))
            good = await CuevanaHttpTransport.FirstTrustedAsync(host, CloudflareShared, ct);
        var result = good is null ? all : [good, .. all.Where(address => !address.Equals(good))];
        lock (gate) picked[host] = (result, good is not null, DateTime.UtcNow.AddMinutes(good is null ? 1 : 10));
        return (result, good is not null);
    }

    private static bool IsCloudflare(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        return b.Length == 4
            ? b[0] == 104 && b[1] is >= 16 and <= 31 || b[0] == 172 && b[1] is >= 64 and <= 71 ||
              b[0] == 188 && b[1] == 114 && b[2] is >= 96 and <= 99 || b[0] == 162 && b[1] is 158 or 159
            : b[0] == 0x26 && b[1] == 0x06 && b[2] == 0x47 && b[3] == 0x00 || b[0] == 0x2a && b[1] == 0x06 && b[2] == 0x98 && b[3] == 0xc1;
    }

    private static async Task<IPAddress[]> QueryAsync(string host, CancellationToken ct) =>
        (await CuevanaHttpTransport.ReadPublicDnsFamiliesAsync(type => CuevanaHttpTransport.QuerySecureDnsAsync(host, type, ct), ct))
            .OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).ToArray();
}

/// <summary>
/// Intermediario local (solo en 127.0.0.1) para los visores web: el visor le pide «conéctame a host:puerto» y él busca la
/// dirección con <see cref="SecureDns"/> y une las dos conexiones. No descifra nada: el TLS va de extremo a extremo.
/// </summary>
public static class SecureDnsProxy
{
    private static readonly object gate = new();
    private static TcpListener? listener;

    /// <summary>Puerto del intermediario (lo arranca la primera vez).</summary>
    public static int Port
    {
        get
        {
            lock (gate)
            {
                if (listener is null)
                {
                    listener = new TcpListener(IPAddress.Loopback, 0);
                    listener.Start();
                    _ = AcceptAsync(listener);
                }
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
        }
    }

    public static string Address => $"127.0.0.1:{Port}";

    private static async Task AcceptAsync(TcpListener server)
    {
        while (true)
        {
            TcpClient client;
            try { client = await server.AcceptTcpClientAsync(); }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private static async Task HandleAsync(TcpClient client)
    {
        using var _ = client;
        client.NoDelay = true;
        var local = client.GetStream();
        try
        {
            var (header, extra) = await ReadHeaderAsync(local);
            if (header is null) return;
            var lines = header.Split("\r\n");
            var parts = lines[0].Split(' ');
            if (parts.Length != 3) { await RespondAsync(local, "400 Bad Request"); return; }

            string host; int port; byte[] forward;
            if (parts[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
            {
                (host, port) = SplitHostPort(parts[1], 443);
                forward = extra;
            }
            else if (Uri.TryCreate(parts[1], UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp)
            {
                (host, port) = (uri.IdnHost, uri.Port);
                // Petición HTTP sin cifrar: se reescribe a la forma normal y se cierra al acabar (una petición por conexión).
                var rebuilt = new StringBuilder($"{parts[0]} {uri.PathAndQuery} {parts[2]}\r\n");
                foreach (var line in lines.Skip(1))
                {
                    if (line.Length == 0 || line.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase) ||
                        line.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase)) continue;
                    rebuilt.Append(line).Append("\r\n");
                }
                rebuilt.Append("Connection: close\r\n\r\n");
                forward = [.. Encoding.Latin1.GetBytes(rebuilt.ToString()), .. extra];
            }
            else { await RespondAsync(local, "400 Bad Request"); return; }

            using var upstream = await ConnectAsync(host, port);
            if (upstream is null) { await RespondAsync(local, "502 Bad Gateway"); return; }
            var remote = new NetworkStream(upstream, ownsSocket: false);
            if (parts[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                await local.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray());
            if (forward.Length > 0) await remote.WriteAsync(forward);

            var up = local.CopyToAsync(remote);
            var down = remote.CopyToAsync(local);
            await Task.WhenAny(up, down);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
        }
    }

    private static async Task<Socket?> ConnectAsync(string host, int port)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var addresses = SecureDns.Active ? await SecureDns.ConnectableAsync(host, port, deadline.Token) : [];
        if (addresses.Length == 0)
        {
            try { addresses = await Dns.GetHostAddressesAsync(host, deadline.Token); }
            catch (SocketException) { return null; }
        }
        // Nunca hacia el propio equipo: evita bucles con el intermediario.
        addresses = addresses.Where(address => !IPAddress.IsLoopback(address)).ToArray();
        if (addresses.Length == 0) return null;
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, port, deadline.Token);
            return socket;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            socket.Dispose();
            return null;
        }
    }

    private static (string Host, int Port) SplitHostPort(string target, int fallback)
    {
        if (target.StartsWith('['))
        {
            var end = target.IndexOf(']');
            var ip = target[1..end];
            return (ip, end + 2 < target.Length && int.TryParse(target[(end + 2)..], out var p6) ? p6 : fallback);
        }
        var colon = target.LastIndexOf(':');
        return colon > 0 && int.TryParse(target[(colon + 1)..], out var p) ? (target[..colon], p) : (target, fallback);
    }

    private static async Task<(string? Header, byte[] Extra)> ReadHeaderAsync(Stream stream)
    {
        var buffer = new byte[16384];
        var length = 0;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), deadline.Token);
            if (read == 0) return (null, []);
            length += read;
            var end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8);
            if (end >= 0)
                return (Encoding.Latin1.GetString(buffer, 0, end), buffer[(end + 4)..length]);
        }
        return (null, []);
    }

    private static Task RespondAsync(Stream stream, string status) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")).AsTask();
}
