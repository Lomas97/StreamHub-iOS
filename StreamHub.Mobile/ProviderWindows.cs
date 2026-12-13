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

    public static string? Frame(Uri url) =>
        url.IdnHost == "hqq.tv" && NativePageAddresses.IsHDFullPlayer(url)
        ? $$"""
          <!doctype html><meta name="viewport" content="width=device-width,initial-scale=1">
          <style>body{margin:0;background:black}iframe{width:100%;height:100%;border:0;position:fixed;inset:0}</style>
          <iframe allowfullscreen allow="autoplay; fullscreen; encrypted-media; picture-in-picture" src="{{System.Net.WebUtility.HtmlEncode(url.AbsoluteUri)}}"></iframe>
          """ : null;

    public static bool Allows(Uri origin, Uri destination)
    {
        if (destination is not { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0, IsDefaultPort: true }) return false;
        if (origin.IdnHost == "hqq.tv" && NativePageAddresses.IsHDFullPlayer(origin)) return false;
        if (origin.IdnHost == "streamtape.com") return origin == destination;
        return origin.IdnHost == destination.IdnHost ||
            (origin.IdnHost, destination.IdnHost) is ("powvideo.org", "powwideo.org") or
                ("streamplay.to", "straemplay.org") or ("mixdrop.bz", "mxdrop.click");
    }
}
