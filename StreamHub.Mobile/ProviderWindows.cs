using System.Net;
using System.Net.Sockets;
using System.Text;
using StreamHub.Services;

namespace StreamHub.Mobile;

public static class ProviderWindows
{
    // Doble toque en el tercio izquierdo o derecho del vídeo: retrocede o avanza 10 s (se acumula con más toques).
    // Va en cada marco que tenga el vídeo; un toque simple sigue llegando al reproductor como siempre.
    public const string DoubleTapSeek = """
        (() => {
            if (window.streamHubDoubleTap) return;
            window.streamHubDoubleTap = true;
            let last = null, bubble = null, hide = 0, total = 0;
            const video = () => [...document.querySelectorAll('video')]
                .filter(v => Number.isFinite(v.duration) && v.duration > 30 && v.readyState > 0)
                .sort((a, b) => b.clientWidth * b.clientHeight - a.clientWidth * a.clientHeight)[0];
            const show = (forward, seconds, rect) => {
                if (!bubble) {
                    bubble = document.createElement('div');
                    bubble.setAttribute('aria-hidden', 'true');
                    bubble.style.cssText = 'position:fixed;z-index:2147483647;pointer-events:none;padding:14px 18px;border-radius:999px;' +
                        'background:rgba(0,0,0,.55);color:#fff;font:700 16px -apple-system,system-ui,sans-serif;transition:opacity .25s';
                }
                (document.fullscreenElement || document.webkitFullscreenElement || document.body).appendChild(bubble);
                bubble.textContent = forward ? `${seconds} s ⏩` : `⏪ ${seconds} s`;
                bubble.style.top = `${rect.top + rect.height / 2 - 24}px`;
                bubble.style.left = forward ? '' : `${rect.left + rect.width * .12}px`;
                bubble.style.right = forward ? `${innerWidth - rect.right + rect.width * .12}px` : '';
                bubble.style.opacity = '1';
                clearTimeout(hide);
                hide = setTimeout(() => { bubble.style.opacity = '0'; total = 0; }, 700);
            };
            document.addEventListener('touchend', event => {
                const touch = event.changedTouches[0];
                const v = touch && event.touches.length === 0 ? video() : null;
                if (!v) { last = null; return; }
                const rect = v.getBoundingClientRect();
                const x = (touch.clientX - rect.left) / rect.width, y = touch.clientY - rect.top;
                if (y < 0 || y > rect.height || (x > .35 && x < .65)) { last = null; return; }
                const now = Date.now(), forward = x >= .65;
                if (last && now - last.time < 320 && last.forward === forward &&
                    Math.hypot(touch.clientX - last.x, touch.clientY - last.y) < 60) {
                    event.preventDefault();
                    event.stopPropagation();
                    const step = forward ? 10 : -10;
                    v.currentTime = Math.max(0, Math.min(v.duration - 1, v.currentTime + step));
                    total += 10;
                    show(forward, total, rect);
                    last = { time: now, x: touch.clientX, y: touch.clientY, forward };
                    return;
                }
                last = { time: now, x: touch.clientX, y: touch.clientY, forward };
            }, { capture: true, passive: false });
        })()
        """;

    public const string BlockPopups = """
        (() => {
            try { Object.defineProperty(window, 'open', { value: () => null, configurable: false, writable: false }); }
            catch { /* The native window delegate remains in force. */ }
            document.addEventListener('click', e => {
                const a = e.target.closest?.('a[target="_blank"]');
                if (a) e.preventDefault();
            }, true);
        })();
        """;

    public static bool CanFrame(Uri url) => NativePageAddresses.IsHDFullPlayer(url);
    public static bool DesktopEmbed(Uri url) => CanFrame(url) && url.IdnHost is "streamplay.to" or "powvideo.org" or "powwideo.org";
    public static bool PreferFrame(Uri url) => DesktopEmbed(url) || (CanFrame(url) && url.IdnHost == "hqq.tv");

    // Match only the player document (including its known redirects), never ad scripts.
    public static bool IsPlayerNavigation(Uri origin, Uri destination) =>
        CanFrame(origin) && Allows(origin, destination) && origin.AbsolutePath == destination.AbsolutePath;

    public static string HttpIssue(Uri destination, long status, bool framed) =>
        $"{destination.IdnHost} · {(framed ? "marco" : "visor")} · HTTP {status}" +
        (status == 403 ? " · Acceso rechazado." : status == 404 ? " · Enlace no encontrado." : ".");

    public static string? Frame(Uri url) =>
        CanFrame(url)
        ? $$"""
          <!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
          <style>body{margin:0;background:black}iframe{width:100%;height:100%;border:0;position:fixed;inset:0}</style>
          <iframe allowfullscreen referrerpolicy="strict-origin-when-cross-origin" allow="autoplay; fullscreen; encrypted-media; picture-in-picture" src="{{System.Net.WebUtility.HtmlEncode(url.AbsoluteUri)}}"></iframe>
          """ : null;

    // Serve only the player wrapper. No remote requests pass through this listener.
    public sealed class LocalPlayer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly byte[] body;
        private readonly string headers;
        private readonly string requestTarget;

        public LocalPlayer(Uri source)
        {
            if (!DesktopEmbed(source)) throw new ArgumentException("Reproductor no permitido.", nameof(source));
            body = Encoding.UTF8.GetBytes(Frame(source)!);
            var allowedFrames = source.IdnHost == "streamplay.to"
                ? "https://streamplay.to https://straemplay.org"
                : "https://powvideo.org https://powwideo.org";
            headers = $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\n" +
                "Cache-Control: no-store\r\nReferrer-Policy: strict-origin-when-cross-origin\r\nX-Content-Type-Options: nosniff\r\n" +
                $"Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; frame-src {allowedFrames}; frame-ancestors 'none'\r\n" +
                "Connection: close\r\n\r\n";
            requestTarget = "/player/" + Guid.NewGuid().ToString("N");
            listener.Start(4);
            Address = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}{requestTarget}");
            _ = ServeAsync();
        }

        public Uri Address { get; }

        private async Task ServeAsync()
        {
            while (true)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException) { return; }

                using (client)
                using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                {
                    try
                    {
                        var stream = client.GetStream();
                        var buffer = new byte[4096];
                        var total = 0;
                        while (total < buffer.Length)
                        {
                            var bytes = await stream.ReadAsync(buffer.AsMemory(total), deadline.Token).ConfigureAwait(false);
                            if (bytes == 0) break;
                            total += bytes;
                            var text = Encoding.ASCII.GetString(buffer, 0, total);
                            var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                            if (end < 0) continue;
                            var lines = text[..end].Split("\r\n");
                            var valid = lines[0] == $"GET {requestTarget} HTTP/1.1" &&
                                lines.Count(line => line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) == 1 &&
                                lines.Any(line => line.Equals($"Host: {Address.Authority}", StringComparison.OrdinalIgnoreCase));
                            var response = valid ? headers : "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), deadline.Token).ConfigureAwait(false);
                            if (valid) await stream.WriteAsync(body, deadline.Token).ConfigureAwait(false);
                            break;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { }
                }
            }
        }

        public void Dispose() => listener.Stop();
    }

    private static readonly HashSet<string> YouTubeHosts =
        ["www.youtube.com", "m.youtube.com", "youtube.com", "consent.youtube.com"];

    public static bool Allows(Uri origin, Uri destination, bool framed = false)
    {
        if (destination is not { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0, IsDefaultPort: true }) return false;
        if (framed) return false;
        if (origin.IdnHost == "streamtape.com") return origin == destination;
        // Tráileres: YouTube salta a m.youtube.com en móvil y, en la UE, pasa antes por su página de cookies.
        if (YouTubeHosts.Contains(origin.IdnHost)) return YouTubeHosts.Contains(destination.IdnHost);
        if (origin.IdnHost == "jkanime.net")
            return AnimeCatalog.IsJkAnimePage(destination) && destination.Segments[1] == origin.Segments[1];
        return origin.IdnHost == destination.IdnHost ||
            (origin.IdnHost, destination.IdnHost) is ("powvideo.org", "powwideo.org") or
                ("streamplay.to", "straemplay.org") or ("mixdrop.bz", "mxdrop.click") or ("mixdrop.bz", "mxdrop.st");
    }
}
