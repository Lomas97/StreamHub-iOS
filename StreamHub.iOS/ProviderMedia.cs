using Foundation;
using WebKit;

namespace StreamHub.iOS;

/// <summary>
/// Mi reproductor en el iPhone: WKWebView no deja ver las peticiones de la página, así que en cada marco del servidor un
/// guion apunta el vídeo que pide (XMLHttpRequest, fetch y el src del vídeo: listas .m3u8/master.txt y .mp4) y, mientras
/// avanza, el minuto y la duración. Solo pasa eso (direcciones http/https y dos números) al visor, que lo valida.
/// </summary>
internal sealed class ProviderMediaHandler(Action<string, string, string> media, Action<double, double> state) : NSObject, IWKScriptMessageHandler
{
    public const string Name = "streamhubMedia";

    public const string Script = """
        (() => {
            if (window.__streamHubMedia) return;
            window.__streamHubMedia = true;
            const post = m => { try { webkit.messageHandlers.streamhubMedia.postMessage(m); } catch (e) { } };
            const seen = new Set();
            const look = raw => {
                if (!raw || typeof raw !== 'string') return;
                let url;
                try { url = new URL(raw, location.href).href; } catch (e) { return; }
                if (!/^https?:/i.test(url) || seen.has(url)) return;
                const path = url.split(/[?#]/, 1)[0].toLowerCase();
                if (!/\.(m3u8|mp4|m4v)$/.test(path) && !/\/master\.txt$/.test(path)) return;
                seen.add(url);
                post({ kind: 'url', url, page: location.href, ua: navigator.userAgent });
            };
            const open = XMLHttpRequest.prototype.open;
            XMLHttpRequest.prototype.open = function (method, url) { try { look(String(url)); } catch (e) { } return open.apply(this, arguments); };
            if (window.fetch) {
                const fetch = window.fetch;
                window.fetch = function (input) { try { look(typeof input === 'string' ? input : input && input.url); } catch (e) { } return fetch.apply(this, arguments); };
            }
            const src = Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype, 'src');
            if (src && src.set) Object.defineProperty(HTMLMediaElement.prototype, 'src', {
                configurable: true, enumerable: src.enumerable, get: src.get,
                set(value) { try { look(String(value)); } catch (e) { } return src.set.call(this, value); }
            });
            setInterval(() => {
                const v = [...document.querySelectorAll('video')].find(x => !x.paused && x.readyState > 1 && x.currentTime > 0);
                if (!v) return;
                if (v.currentSrc && !/^blob:/.test(v.currentSrc)) look(v.currentSrc);
                if (Number.isFinite(v.duration) && v.duration > 0) post({ kind: 'state', t: v.currentTime, d: v.duration });
            }, 2000);
        })();
        """;

    [Export("userContentController:didReceiveScriptMessage:")]
    public void DidReceiveScriptMessage(WKUserContentController userContentController, WKScriptMessage message)
    {
        if (message.Body is not NSDictionary body || body["kind"]?.ToString() is not { } kind) return;
        if (kind == "url" && body["url"]?.ToString() is { Length: < 4096 } url && body["page"]?.ToString() is { Length: < 4096 } page)
            media(url, page, body["ua"]?.ToString() ?? "");
        else if (kind == "state" && body["t"] is NSNumber t && body["d"] is NSNumber d)
            state(t.DoubleValue, d.DoubleValue);
    }
}
