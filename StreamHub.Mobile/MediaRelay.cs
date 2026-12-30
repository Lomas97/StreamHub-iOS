using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace StreamHub.Mobile;

/// <summary>
/// Intermediario local (127.0.0.1) para que el reproductor de StreamHub reproduzca el vídeo que pide la página de un
/// servidor con lo que ese servidor exige: Referer/Origin de su página, sus cookies y el navegador del visor. Reescribe las
/// listas .m3u8 para que cada trozo vuelva a pasar por aquí y añade CORS. Solo sirve direcciones firmadas (HMAC) por el
/// propio visor y nunca de la red de casa ni del propio aparato. Es el mismo que CastRelay.Local de Android, sin Android:
/// lo usa el iPhone (las cookies del visor se le pasan al soltar la página).
/// </summary>
public sealed partial class MediaRelay : IDisposable
{
    private static readonly HttpClient Upstream = new(new HttpClientHandler
    { AllowAutoRedirect = true, AutomaticDecompression = DecompressionMethods.All, UseCookies = false })
    { Timeout = TimeSpan.FromSeconds(40) };

    private readonly TcpListener listener;
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
    private readonly CancellationTokenSource stop = new();
    private volatile string? referer;
    private volatile string? userAgent;
    private volatile Func<Uri, string?>? cookies;

    public static Action<string> Log { get; set; } = _ => { };

    private MediaRelay()
    {
        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _ = AcceptAsync();
    }

    private int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    private static MediaRelay? local;

    /// <summary>El intermediario del aparato; dura lo que la app.</summary>
    public static MediaRelay? Local
    {
        get
        {
            if (local is not null) return local;
            try { return local = new MediaRelay(); }
            catch (SocketException) { return null; }
        }
    }

    /// <summary>Dirección local para este vídeo, con las cabeceras y las cookies del visor que lo pidió.</summary>
    public Uri Publish(Uri source, string? pageReferer, string? agent, Func<Uri, string?>? cookieHeader)
    {
        referer = pageReferer;
        userAgent = agent;
        cookies = cookieHeader;
        return Sign(source);
    }

    private Uri Sign(Uri source)
    {
        var raw = Encoding.UTF8.GetBytes(source.AbsoluteUri);
        var name = Path.GetExtension(source.AbsolutePath).ToLowerInvariant() switch
        {
            ".m3u8" or ".m3u" => "v.m3u8",
            ".mp4" or ".m4v" => "v.mp4",
            ".ts" => "v.ts",
            ".vtt" => "v.vtt",
            ".m4s" => "v.m4s",
            ".aac" => "v.aac",
            _ => "v"
        };
        return new Uri($"http://127.0.0.1:{Port}/{Base64Url(raw)}/{Base64Url(Mac(raw))}/{name}");
    }

    private byte[] Mac(byte[] data) => HMACSHA256.HashData(key, data)[..12];

    private static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[]? FromBase64Url(string text)
    {
        var padded = text.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        try { return Convert.FromBase64String(padded); }
        catch (FormatException) { return null; }
    }

    /// <summary>Solo internet: nada del propio aparato ni de la red de casa (una página no puede usarlo para llegar ahí).</summary>
    public static bool IsPublic(Uri source)
    {
        if (source.Scheme is not ("https" or "http") || source.IsLoopback) return false;
        var host = source.IdnHost;
        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase) ||
            !host.Contains('.')) return false;
        if (!IPAddress.TryParse(host.Trim('[', ']'), out var ip)) return true;
        if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal) return false;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && !ip.IsIPv4MappedToIPv6) return true;
        var b = ip.MapToIPv4().GetAddressBytes();
        return !(b[0] is 10 or 127 or 0 || b[0] == 169 && b[1] == 254 || b[0] == 172 && b[1] is >= 16 and <= 31 ||
                 b[0] == 192 && b[1] == 168 || b[0] == 100 && b[1] is >= 64 and <= 127);
    }

    private async Task AcceptAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(stop.Token); }
            catch (Exception) when (stop.IsCancellationRequested) { return; }
            catch (SocketException) { continue; }
            _ = ServeAsync(client);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        client.NoDelay = true;
        var stream = client.GetStream();
        try
        {
            var head = await ReadHeadAsync(stream);
            if (head is null) return;
            var lines = head.Split("\r\n");
            var first = lines[0].Split(' ');
            if (first.Length < 2) return;
            string? range = null;
            foreach (var line in lines.Skip(1))
                if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) range = line[6..].Trim();
            if (first[0] == "OPTIONS") { await WriteHeadAsync(stream, 204, "No Content", null, 0, null); return; }
            if (first[0] is not ("GET" or "HEAD")) { await WriteHeadAsync(stream, 405, "Method Not Allowed", null, 0, null); return; }
            var parts = first[1].Split('?')[0].Trim('/').Split('/');
            var raw = parts.Length >= 2 ? FromBase64Url(parts[0]) : null;
            var mac = parts.Length >= 2 ? FromBase64Url(parts[1]) : null;
            if (raw is null || mac is null || !CryptographicOperations.FixedTimeEquals(mac, Mac(raw)) ||
                !Uri.TryCreate(Encoding.UTF8.GetString(raw), UriKind.Absolute, out var source) || !IsPublic(source))
            {
                await WriteHeadAsync(stream, 403, "Forbidden", null, 0, null);
                return;
            }
            await RelayAsync(stream, source, range, first[0] == "HEAD");
        }
        catch (Exception exception) when (exception is IOException or SocketException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            Log("Intermediario: " + exception.Message);
        }
    }

    private async Task RelayAsync(NetworkStream stream, Uri source, string? range, bool headOnly)
    {
        HttpRequestMessage Request()
        {
            var message = new HttpRequestMessage(HttpMethod.Get, source);
            if (referer is { Length: > 0 } page && Uri.TryCreate(page, UriKind.Absolute, out var pageUri))
            {
                message.Headers.TryAddWithoutValidation("Referer", page);
                message.Headers.TryAddWithoutValidation("Origin", pageUri.GetLeftPart(UriPartial.Authority));
            }
            if (userAgent is { Length: > 0 } agent) message.Headers.TryAddWithoutValidation("User-Agent", agent);
            message.Headers.TryAddWithoutValidation("Accept", "*/*");
            if (range is not null) message.Headers.TryAddWithoutValidation("Range", range);
            if (cookies?.Invoke(source) is { Length: > 0 } cookie) message.Headers.TryAddWithoutValidation("Cookie", cookie);
            return message;
        }

        // 429 justo al pasar de la página a mi reproductor (7Movies: una descarga a la vez y la página aún no la había soltado):
        // se espera y se repite un par de veces.
        HttpResponseMessage? attempt = null;
        for (var round = 0; ; round++)
        {
            using var message = Request();
            attempt = await Upstream.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, stop.Token);
            if ((int)attempt.StatusCode != 429 || round == 3) break;
            attempt.Dispose();
            await Task.Delay(TimeSpan.FromSeconds(1.5 * (round + 1)), stop.Token);
        }
        using var response = attempt;
        var final = response.RequestMessage?.RequestUri ?? source;
        var type = response.Content.Headers.ContentType?.MediaType ?? "";
        var status = (int)response.StatusCode;
        if (status >= 400)
        {
            Log($"{status} {source.Host}{source.AbsolutePath}");
            await WriteHeadAsync(stream, status, response.ReasonPhrase ?? "Error", null, 0, null);
            return;
        }
        var playlist = type.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) ||
            final.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
        if (!playlist && response.Content.Headers.ContentLength is null or < 2_000_000)
        {
            // Algunas listas llegan como text/plain o sin extensión: se mira el principio.
            var bytes = await response.Content.ReadAsByteArrayAsync(stop.Token);
            if (bytes.Length > 7 && Encoding.ASCII.GetString(bytes, 0, 7) == "#EXTM3U")
            {
                await WritePlaylistAsync(stream, Encoding.UTF8.GetString(bytes), final, headOnly);
                return;
            }
            await WriteHeadAsync(stream, status, response.ReasonPhrase ?? "OK", type, bytes.Length, response.Content.Headers.ContentRange?.ToString());
            if (!headOnly) await stream.WriteAsync(bytes, stop.Token);
            return;
        }
        if (playlist)
        {
            // Con nombre de lista pero sin ser una (Koddo da JSON en un «master.m3u8»): se pasa tal cual, sin reescribirla.
            var text = await response.Content.ReadAsStringAsync(stop.Token);
            if (text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith("#EXTM3U", StringComparison.Ordinal))
                await WritePlaylistAsync(stream, text, final, headOnly);
            else
            {
                Log($"no es una lista {source.Host}{source.AbsolutePath}");
                var raw = Encoding.UTF8.GetBytes(text);
                await WriteHeadAsync(stream, 502, "Not a playlist", "text/plain", raw.Length, null);
                if (!headOnly) await stream.WriteAsync(raw, stop.Token);
            }
            return;
        }
        await WriteHeadAsync(stream, status, response.ReasonPhrase ?? "OK", type, response.Content.Headers.ContentLength,
            response.Content.Headers.ContentRange?.ToString());
        if (headOnly) return;
        await using var body = await response.Content.ReadAsStreamAsync(stop.Token);
        await body.CopyToAsync(stream, 81920, stop.Token);
    }

    private async Task WritePlaylistAsync(NetworkStream stream, string text, Uri baseUri, bool headOnly)
    {
        var output = new StringBuilder(text.Length + 512);
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0) { output.Append('\n'); continue; }
            if (line[0] != '#')
            {
                output.Append(Uri.TryCreate(baseUri, line.Trim(), out var target) ? Sign(target).AbsoluteUri : line).Append('\n');
                continue;
            }
            output.Append(UriAttribute().Replace(line, m =>
                Uri.TryCreate(baseUri, m.Groups[1].Value, out var target) ? $"URI=\"{Sign(target).AbsoluteUri}\"" : m.Value)).Append('\n');
        }
        var bytes = Encoding.UTF8.GetBytes(output.ToString());
        await WriteHeadAsync(stream, 200, "OK", "application/vnd.apple.mpegurl", bytes.Length, null);
        if (!headOnly) await stream.WriteAsync(bytes, stop.Token);
    }

    private static async Task<string?> ReadHeadAsync(NetworkStream stream)
    {
        var buffer = new byte[8192];
        var used = 0;
        while (used < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(used));
            if (read == 0) return null;
            used += read;
            var text = Encoding.ASCII.GetString(buffer, 0, used);
            var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end >= 0) return text[..end];
        }
        return null;
    }

    private static Task WriteHeadAsync(NetworkStream stream, int status, string reason, string? type, long? length, string? contentRange)
    {
        var head = new StringBuilder($"HTTP/1.1 {status} {reason}\r\n")
            .Append("Access-Control-Allow-Origin: *\r\nAccess-Control-Allow-Headers: *\r\nAccess-Control-Allow-Methods: GET, HEAD, OPTIONS\r\n")
            .Append("Access-Control-Expose-Headers: Content-Length, Content-Range, Accept-Ranges\r\nAccept-Ranges: bytes\r\nConnection: close\r\nCache-Control: no-store\r\n");
        if (type is { Length: > 0 }) head.Append("Content-Type: ").Append(type).Append("\r\n");
        if (length is not null) head.Append("Content-Length: ").Append(length.Value).Append("\r\n");
        if (contentRange is { Length: > 0 }) head.Append("Content-Range: ").Append(contentRange).Append("\r\n");
        head.Append("\r\n");
        return stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString())).AsTask();
    }

    [GeneratedRegex("URI=\"([^\"]+)\"")]
    private static partial Regex UriAttribute();

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
        stop.Dispose();
    }
}
