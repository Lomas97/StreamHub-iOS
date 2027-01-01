using Foundation;
using WebKit;

namespace StreamHub.iOS;

/// <summary>
/// Mi reproductor en el iPhone: WKWebView no deja ver las peticiones de la página, así que en cada marco del servidor un
/// guion apunta el vídeo que pide (XMLHttpRequest, fetch y el src del vídeo: listas .m3u8/master.txt y .mp4) y, mientras
/// avanza, el minuto y la duración. Solo pasa eso (direcciones http/https y dos números) al visor, que lo valida.
/// </summary>
internal sealed class ProviderMediaHandler(Action<string, string, string, bool> media, Action<double, double, bool> state) : NSObject, IWKScriptMessageHandler
{
    public const string Name = "streamhubMedia";

    public const string Script = StreamHub.Mobile.ProviderMediaScript.Value;

    [Export("userContentController:didReceiveScriptMessage:")]
    public void DidReceiveScriptMessage(WKUserContentController userContentController, WKScriptMessage message)
    {
        if (message.Body is not NSDictionary body || body["kind"]?.ToString() is not { } kind) return;
        if (kind == "url" && body["url"]?.ToString() is { Length: < 4096 } url && body["page"]?.ToString() is { Length: < 4096 } page)
            media(url, page, body["ua"]?.ToString() ?? "", body["video"] is NSNumber video && video.BoolValue);
        else if (kind == "state" && body["t"] is NSNumber t && body["d"] is NSNumber d)
            state(t.DoubleValue, d.DoubleValue, body["e"] is NSNumber e && e.BoolValue);
    }
}
