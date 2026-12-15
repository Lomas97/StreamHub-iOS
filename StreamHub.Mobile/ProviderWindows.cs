using StreamHub.Services;

namespace StreamHub.Mobile;

public static class ProviderWindows
{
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

    public static bool Allows(Uri origin, Uri destination, bool framed = false)
    {
        if (destination is not { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0, IsDefaultPort: true }) return false;
        if (framed) return false;
        if (origin.IdnHost == "streamtape.com") return origin == destination;
        return origin.IdnHost == destination.IdnHost ||
            (origin.IdnHost, destination.IdnHost) is ("powvideo.org", "powwideo.org") or
                ("streamplay.to", "straemplay.org") or ("mixdrop.bz", "mxdrop.click");
    }
}
