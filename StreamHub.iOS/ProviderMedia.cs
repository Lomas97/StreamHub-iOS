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

    public const string Script = """
        (() => {
            if (window.__streamHubMedia) return;
            window.__streamHubMedia = true;
            const post = m => { try { webkit.messageHandlers.streamhubMedia.postMessage(m); } catch (e) { } };
            const seen = new Set();
            // Una dirección con forma de lista (.m3u8, master.txt) solo vale si lo que llega es una lista de verdad: Koddo pide
            // un «…/master.m3u8» que es su catálogo de fuentes en JSON. Lo que pone el propio vídeo (src) manda sobre lo demás.
            const media = raw => {
                if (!raw || typeof raw !== 'string') return null;
                let url;
                try { url = new URL(raw, location.href).href; } catch (e) { return null; }
                if (!/^https?:/i.test(url)) return null;
                const path = url.split(/[?#]/, 1)[0].toLowerCase();
                if (/\.(mp4|m4v)$/.test(path)) return { url, hls: false };
                if (/\.m3u8$/.test(path) || /\/master\.txt$/.test(path)) return { url, hls: true };
                return null;
            };
            const look = (raw, video) => {
                const m = media(raw);
                if (!m || seen.has(m.url + video)) return;
                seen.add(m.url + video);
                post({ kind: 'url', url: m.url, page: location.href, ua: navigator.userAgent, video: !!video });
            };
            const isList = text => typeof text === 'string' && text.replace(/^\uFEFF/, '').trimStart().startsWith('#EXTM3U');
            const open = XMLHttpRequest.prototype.open;
            XMLHttpRequest.prototype.open = function (method, url) {
                try {
                    const m = media(String(url));
                    if (m && !m.hls) look(m.url, false);
                    else if (m) this.addEventListener('load', () => {
                        try {
                            let text = '';
                            if (this.responseType === '' || this.responseType === 'text') text = this.responseText;
                            else if (this.response instanceof ArrayBuffer) text = new TextDecoder().decode(this.response.slice(0, 16));
                            if (isList(text)) look(m.url, false);
                        } catch (e) { }
                    });
                } catch (e) { }
                return open.apply(this, arguments);
            };
            if (window.fetch) {
                const fetch = window.fetch;
                window.fetch = function (input) {
                    const result = fetch.apply(this, arguments);
                    try {
                        const m = media(typeof input === 'string' ? input : input && input.url);
                        if (m && !m.hls) look(m.url, false);
                        else if (m) result.then(r => r.clone().text()).then(text => { if (isList(text)) look(m.url, false); }).catch(() => { });
                    } catch (e) { }
                    return result;
                };
            }
            const src = Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype, 'src');
            if (src && src.set) Object.defineProperty(HTMLMediaElement.prototype, 'src', {
                configurable: true, enumerable: src.enumerable, get: src.get,
                set(value) { try { look(String(value), true); } catch (e) { } return src.set.call(this, value); }
            });
            // El minuto del vídeo que avanza (en cualquier marco: el visor solo ve el documento de arriba) para «Continuar viendo».
            const playing = () => [...document.querySelectorAll('video')].find(x => (!x.paused || x.ended) && x.readyState > 1 && x.currentTime > 0);
            setInterval(() => {
                const v = playing();
                if (!v) return;
                if (v.currentSrc && !/^blob:/.test(v.currentSrc)) look(v.currentSrc, true);
                if (Number.isFinite(v.duration) && v.duration > 0) post({ kind: 'state', t: v.currentTime, d: v.duration, e: !!v.ended });
            }, 2000);
            // Ir al minuto guardado: el visor lo manda al documento de arriba y cada documento lo pasa a sus marcos.
            const seek = s => {
                const v = playing();
                if (v && Number.isFinite(s) && s > 0 && s < v.duration) v.currentTime = s;
                for (const f of document.querySelectorAll('iframe')) try { f.contentWindow.postMessage({ kind: 'streamhub-seek', s }, '*'); } catch (e) { }
            };
            window.__streamHubSeek = seek;
            addEventListener('message', event => { if (event.data?.kind === 'streamhub-seek' && event.source === parent && window !== top) seek(Number(event.data.s)); });
        })();
        """;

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
