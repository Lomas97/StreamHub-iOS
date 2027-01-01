// Reproductor propio de Big Picture: el escritorio toma el .m3u8/.mp4 que pide la página del servidor y lo pasa aquí
// (a través de su intermediario interno, con el Referer del servidor). Si no arranca, se vuelve al visor en el mismo minuto.
(() => {
    // Anfitrión: el escritorio (WebView2) o, en el móvil, Agile TV y la tele sin PC, el que deje window.streamHubOwnHost
    // ({ post(mensaje), fullscreen?(raíz, vídeo), tv? }): así el mismo reproductor sirve en todas partes. Lo que el anfitrión
    // contesta llega por window.streamHubOwnPlayer.receive(mensaje).
    const desktopHost = !!window.chrome?.webview;
    const host = desktopHost ? { post: message => window.chrome.webview.postMessage(message) } : window.streamHubOwnHost;
    if (!host || window.streamHubOwnPlayer) return;
    const libraryUrl = 'https://cdn.jsdelivr.net/npm/hls.js@1.6.15/dist/hls.min.js';
    // El aspecto es el de StreamHub (Ajustes > Apariencia: data-skin en <html>); sin apariencia, el de siempre (nocturno).
    const skins = ['estreno', 'foco', 'vidrio', 'pop', 'mosaico'];
    const skinOf = () => skins.includes(document.documentElement.dataset.skin) ? document.documentElement.dataset.skin : 'nocturno';
    const subtitleKey = 'streamhub-reproductor-subtitulos';
    const methodsKey = 'streamhub-reproductor-metodos';
    const startLimit = 12000;
    const pendingLimit = 12000;
    let library, current, lastFailure = null;

    // Qué método funcionó con cada servidor incrustado («directo» o «visor»); «visor» se reintenta pasada una semana.
    const methods = () => { try { return JSON.parse(localStorage.getItem(methodsKey) || '{}'); } catch { return {}; } };
    // Cuenta la dirección con la que se abrió el marco (ownSrc).
    const methodKey = frame => {
        try { return (frame.dataset.playerProvider || '') + '|' + new URL(frame.dataset.ownSrc || frame.src).hostname.replace(/^www\./, ''); }
        catch { return ''; }
    };
    const remember = (frame, method) => {
        const key = methodKey(frame);
        if (!key || key.endsWith('|')) return;
        const all = methods();
        all[key] = { metodo: method, fecha: Date.now() };
        localStorage.setItem(methodsKey, JSON.stringify(all));
    };
    // «falla»: el reproductor propio no pudo con ese vídeo, se queda el marco una semana.
    // «pulsar» (antes «visor»): el servidor pide pulsar su «play»; el marco se ve desde el principio y,
    // cuando la persona lo pulsa y llega el enlace, el vídeo pasa igualmente al reproductor de StreamHub.
    const methodOf = frame => {
        const entry = methods()[methodKey(frame)];
        return entry && Date.now() - entry.fecha < 7 * 864e5 ? entry.metodo : null;
    };
    // «falla» ya no deja el servidor fuera: su página se enseña desde el principio (como «pulsar») y, si llega el vídeo,
    // se vuelve a probar el reproductor de StreamHub (un fallo suelto no bloquea el servidor una semana).
    const prefersFrame = frame => methodOf(frame) === 'falla';
    const needsClick = frame => /^(pulsar|visor)$/.test(methodOf(frame) ?? '');

    // «Visor por detrás»: hls.js pide cada lista y trozo al marco del servidor (OwnRelay.cs en el escritorio), que hace la
    // petición desde su propia página. Si el marco no contesta, se usa el intermediario del escritorio.
    const relayLog = [];
    const logRelay = (url, outcome) => { relayLog.push({ url: String(url).slice(0, 160), outcome, at: Date.now() }); if (relayLog.length > 30) relayLog.shift(); };
    function relayFetch(frame, origin, url, range, timeout) {
        return new Promise((resolve, reject) => {
            if (!frame?.isConnected || !frame.contentWindow) { reject(new Error('sin marco')); return; }
            const channel = new MessageChannel();
            const timer = setTimeout(() => { channel.port1.close(); reject(new Error('tiempo')); }, timeout);
            channel.port1.onmessage = ({ data }) => {
                clearTimeout(timer);
                channel.port1.close();
                logRelay(url, data?.error || data?.status);
                if (!data || data.error) reject(new Error(data?.error || 'relevo')); else resolve(data);
            };
            frame.contentWindow.postMessage({ kind: 'streamhub-relay-fetch', origin, url, range }, '*', [channel.port2]);
        });
    }
    // Fuentes del servidor con otros idiomas de audio (Koddo): la lista que guardó el marco.
    function relaySources(frame, origin) {
        return new Promise(resolve => {
            if (!frame?.isConnected || !frame.contentWindow) { resolve(null); return; }
            const channel = new MessageChannel();
            const timer = setTimeout(() => { channel.port1.close(); resolve(null); }, 4000);
            channel.port1.onmessage = ({ data }) => {
                clearTimeout(timer);
                channel.port1.close();
                try { resolve(data?.text ? JSON.parse(data.text) : null); } catch { resolve(null); }
            };
            frame.contentWindow.postMessage({ kind: 'streamhub-relay-sources', origin }, '*', [channel.port2]);
        });
    }
    // Catálogo de subtítulos de la página del servidor (Koddo): los mismos que enseña su reproductor.
    function relaySubCatalog(frame) {
        return new Promise(resolve => {
            if (!frame?.isConnected || !frame.contentWindow) { resolve(null); return; }
            const channel = new MessageChannel();
            const timer = setTimeout(() => { channel.port1.close(); resolve(null); }, 4000);
            channel.port1.onmessage = ({ data }) => {
                clearTimeout(timer);
                channel.port1.close();
                try { resolve(data?.text ? { list: JSON.parse(data.text), url: String(data.url || ''), origin: String(data.origin || '') } : null); }
                catch { resolve(null); }
            };
            frame.contentWindow.postMessage({ kind: 'streamhub-relay-subcatalog', origin: '' }, '*', [channel.port2]);
        });
    }
    // Subtítulos en Latin-1 (muchos españoles antiguos): como UTF-8 las tildes y la ñ salían como «?». Se leen como UTF-8
    // si lo son y, si no, como Windows-1252.
    function decodeText(buffer) {
        try { return new TextDecoder('utf-8', { fatal: true }).decode(buffer); }
        catch { return new TextDecoder('windows-1252').decode(buffer); }
    }
    function utf8Buffer(buffer) {
        try { new TextDecoder('utf-8', { fatal: true }).decode(buffer); return buffer; }
        catch { return new TextEncoder().encode(new TextDecoder('windows-1252').decode(buffer)).buffer; }
    }
    const isSubtitleLoad = context => context?.frag?.type === 'subtitle' || context?.type === 'subtitleTrack';
    // Los trozos de subtítulos que baja hls.js directamente (sin el visor por detrás) pasan por lo mismo.
    function textFixLoader(Base) {
        return class TextFixLoader extends Base {
            load(context, config, callbacks) {
                if (context?.frag?.type === 'subtitle') {
                    const success = callbacks.onSuccess;
                    callbacks = { ...callbacks, onSuccess: (response, stats, ctx, details) => {
                        if (response && response.data instanceof ArrayBuffer) response.data = utf8Buffer(response.data);
                        success(response, stats, ctx, details);
                    } };
                }
                super.load(context, config, callbacks);
            }
        };
    }
    function relayLoader(frame, origin) {
        return class RelayLoader {
            constructor() { this.stats = this.newStats(); this.context = null; this.aborted = false; }
            newStats() {
                return { aborted: false, loaded: 0, retry: 0, total: 0, chunkCount: 0, bwEstimate: 0,
                    loading: { start: 0, first: 0, end: 0 }, parsing: { start: 0, end: 0 }, buffering: { start: 0, first: 0, end: 0 } };
            }
            load(context, config, callbacks) {
                this.context = context;
                const stats = this.stats;
                stats.loading.start = performance.now();
                const range = Number.isFinite(context.rangeEnd) && context.rangeEnd > 0
                    ? `bytes=${context.rangeStart || 0}-${context.rangeEnd - 1}` : null;
                const timeout = config.loadPolicy?.maxLoadTimeMs || config.timeout || 30000;
                relayFetch(frame, origin, context.url, range, timeout).then(result => {
                    if (this.aborted) return;
                    stats.loading.first = stats.loading.end = performance.now();
                    if (result.status < 200 || result.status >= 300) {
                        callbacks.onError({ code: result.status, text: 'HTTP ' + result.status }, context, null, stats);
                        return;
                    }
                    const binary = context.responseType === 'arraybuffer';
                    const data = binary ? (isSubtitleLoad(context) ? utf8Buffer(result.buffer) : result.buffer) : decodeText(result.buffer);
                    stats.loaded = stats.total = result.buffer.byteLength;
                    callbacks.onSuccess({ url: result.url || context.url, data, code: result.status }, stats, context, null);
                }, error => {
                    if (this.aborted) return;
                    if (error.message === 'tiempo') callbacks.onTimeout(stats, context, null);
                    else callbacks.onError({ code: 0, text: error.message }, context, null, stats);
                });
            }
            abort() { this.aborted = true; this.stats.aborted = true; }
            destroy() { this.aborted = true; this.context = null; }
        };
    }
    const holdFrame = (frame, hold) => { try { frame?.contentWindow?.postMessage({ kind: 'streamhub-relay-hold', hold }, '*'); } catch { } };

    const icon = {
        back10: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M3 12a9 9 0 1 0 3-6.7"/><path d="M3 4v5h5"/></svg>',
        fwd10: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M21 12a9 9 0 1 1-3-6.7"/><path d="M21 4v5h-5"/></svg>',
        play: '<svg viewBox="0 0 24 24" fill="currentColor" aria-hidden="true"><path d="M7 4.5v15a1 1 0 0 0 1.5.86l12.5-7.5a1 1 0 0 0 0-1.72L8.5 3.64A1 1 0 0 0 7 4.5z"/></svg>',
        pause: '<svg viewBox="0 0 24 24" fill="currentColor" aria-hidden="true"><rect x="6" y="4" width="4" height="16" rx="1"/><rect x="14" y="4" width="4" height="16" rx="1"/></svg>',
        full: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5"/></svg>',
        volume: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 9v6h4l5 4V5L8 9z"/><path d="M16.5 8.5a5 5 0 0 1 0 7"/></svg>',
        muted: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 9v6h4l5 4V5L8 9z"/><path d="M17 9l5 6M22 9l-5 6"/></svg>',
        prev: '<svg viewBox="0 0 24 24" fill="currentColor" aria-hidden="true"><rect x="4" y="5" width="2.6" height="14" rx="1"/><path d="M20 5.9v12.2a1 1 0 0 1-1.55.83L9.6 12.83a1 1 0 0 1 0-1.66l8.85-6.1A1 1 0 0 1 20 5.9z"/></svg>',
        next: '<svg viewBox="0 0 24 24" fill="currentColor" aria-hidden="true"><rect x="17.4" y="5" width="2.6" height="14" rx="1"/><path d="M4 5.9v12.2a1 1 0 0 0 1.55.83l8.85-6.1a1 1 0 0 0 0-1.66L5.55 5.07A1 1 0 0 0 4 5.9z"/></svg>',
    };

    // DASH (.mpd): dash.js, la librería oficial del DASH Industry Forum, solo cuando hace falta.
    const dashUrl = 'https://cdn.jsdelivr.net/npm/dashjs@4.7.4/dist/dash.all.min.js';
    let dashLibrary;
    function loadDash() {
        if (window.dashjs) return Promise.resolve(window.dashjs);
        dashLibrary ??= new Promise((resolve, reject) => {
            const script = document.createElement('script');
            script.src = dashUrl;
            script.onerror = () => { script.remove(); dashLibrary = undefined; reject(new Error('dash.js')); };
            script.onload = () => window.dashjs ? resolve(window.dashjs) : reject(new Error('dash.js'));
            document.head.append(script);
        });
        return dashLibrary;
    }
    // dash.js pide con XMLHttpRequest: mientras suena un DASH de un marco, las peticiones a otros sitios salen por el marco
    // del servidor (relayFetch), con su Referer y su origen; las de StreamHub siguen igual.
    const NativeXHR = window.XMLHttpRequest;
    let dashRelay = null;
    class RelayXHR extends NativeXHR {
        open(method, url) {
            let target = null;
            try { target = new URL(url, location.href); } catch { }
            this._relay = dashRelay && target && target.origin !== location.origin && /^https:$/.test(target.protocol) ? { url: target.href, relay: dashRelay } : null;
            if (!this._relay) return super.open(...arguments);
            this._range = null;
        }
        setRequestHeader(name, value) {
            if (!this._relay) return super.setRequestHeader(name, value);
            if (/^range$/i.test(name)) this._range = value;
        }
        getResponseHeader(name) {
            if (!this._relay) return super.getResponseHeader(name);
            const key = String(name).toLowerCase();
            return key === 'content-type' ? this._type || null : key === 'content-length' ? String(this._size ?? '') || null : null;
        }
        getAllResponseHeaders() {
            if (!this._relay) return super.getAllResponseHeaders();
            return (this._type ? 'content-type: ' + this._type + '\r\n' : '') + 'content-length: ' + (this._size ?? 0) + '\r\n';
        }
        abort() {
            if (!this._relay) return super.abort();
            this._aborted = true;
            this._fire('abort');
            this._fire('loadend');
        }
        _set(values) { for (const [key, value] of Object.entries(values)) Object.defineProperty(this, key, { value, configurable: true }); }
        _fire(type) { try { this.dispatchEvent(new ProgressEvent(type, { lengthComputable: !!this._size, loaded: this._size || 0, total: this._size || 0 })); } catch { } }
        send(body) {
            if (!this._relay) return super.send(body);
            const { url, relay } = this._relay;
            this._set({ readyState: 1 });
            relayFetch(relay.frame, relay.origin, url, this._range, 30000).then(data => {
                if (this._aborted) return;
                const buffer = data.buffer || new ArrayBuffer(0);
                this._type = data.type || '';
                this._size = buffer.byteLength;
                const text = this.responseType === '' || this.responseType === 'text';
                const decoded = text || this.responseType === 'json' ? decodeText(buffer) : null;
                const response = text ? decoded : this.responseType === 'json' ? (() => { try { return JSON.parse(decoded); } catch { return null; } })()
                    : this.responseType === 'blob' ? new Blob([buffer], { type: this._type }) : buffer;
                this._set({ readyState: 4, status: data.status, statusText: String(data.status), responseURL: data.url || url, response,
                    ...(text ? { responseText: decoded } : {}) });
                this._fire('readystatechange');
                this._fire('progress');
                this._fire('load');
                this._fire('loadend');
            }, () => {
                if (this._aborted) return;
                this._set({ readyState: 4, status: 0 });
                this._fire('readystatechange');
                this._fire('error');
                this._fire('loadend');
            });
        }
    }
    window.XMLHttpRequest = RelayXHR;
    function loadLibrary() {
        if (window.Hls) return Promise.resolve(window.Hls);
        library ??= new Promise((resolve, reject) => {
            const script = document.createElement('script');
            script.src = libraryUrl;
            script.onerror = () => { script.remove(); library = undefined; reject(new Error('hls.js')); };
            script.onload = () => window.Hls ? resolve(window.Hls) : reject(new Error('hls.js'));
            document.head.append(script);
        });
        return library;
    }

    const send = message => { try { host.post(message); } catch { } };
    // Escuchar la voz necesita el PC (ffmpeg + whisper): el móvil sin PC vinculado y la tele sin PC no lo tienen.
    const speechReady = () => typeof host.speech !== 'function' || !!host.speech();
    const clock = seconds => {
        if (!Number.isFinite(seconds) || seconds < 0) return '0:00';
        const s = Math.floor(seconds % 60), m = Math.floor(seconds / 60) % 60, h = Math.floor(seconds / 3600);
        return (h ? h + ':' + String(m).padStart(2, '0') : m) + ':' + String(s).padStart(2, '0');
    };
    const language = code => {
        const value = String(code || '').toLowerCase();
        for (const code of [value.replace('_', '-'), value.split(/[-_]/)[0]]) {
            try {
                const name = new Intl.DisplayNames(['es'], { type: 'language' }).of(code);
                if (name && name.toLowerCase() !== code) return name[0].toUpperCase() + name.slice(1);
            } catch { }
        }
        return code || 'Pista';
    };
    const spanish = track => /^(es|spa)\b/i.test(track.lang || '') || /espa|castell|latino/i.test(track.name || '');

    // Banderas de los idiomas de subtítulos (SVG: Windows no dibuja las banderas emoji). Sin bandera, el código del idioma.
    const flagSvg = (() => {
        const svg = body => `<svg viewBox="0 0 30 20" aria-hidden="true">${body}</svg>`;
        const rows = (...c) => svg(c.map((color, i) => `<rect y="${(i * 20 / c.length).toFixed(2)}" width="30" height="${(20 / c.length + .2).toFixed(2)}" fill="${color}"/>`).join(''));
        const cols = (...c) => svg(c.map((color, i) => `<rect x="${(i * 30 / c.length).toFixed(2)}" width="${(30 / c.length + .2).toFixed(2)}" height="20" fill="${color}"/>`).join(''));
        const cross = (field, line, inner) => svg(`<rect width="30" height="20" fill="${field}"/><path d="M11 0V20M0 10H30" stroke="${line}" stroke-width="${inner ? 5 : 3.6}"/>` +
            (inner ? `<path d="M11 0V20M0 10H30" stroke="${inner}" stroke-width="2.4"/>` : ''));
        return {
            es: svg('<rect width="30" height="20" fill="#c60b1e"/><rect y="5" width="30" height="10" fill="#ffc400"/>'),
            en: svg('<rect width="30" height="20" fill="#012169"/><path d="M0 0L30 20M30 0L0 20" stroke="#fff" stroke-width="4"/><path d="M0 0L30 20M30 0L0 20" stroke="#c8102e" stroke-width="1.5"/><path d="M15 0V20M0 10H30" stroke="#fff" stroke-width="6.5"/><path d="M15 0V20M0 10H30" stroke="#c8102e" stroke-width="3.6"/>'),
            fr: cols('#0055a4', '#fff', '#ef4135'), it: cols('#009246', '#fff', '#ce2b37'), ro: cols('#002b7f', '#fcd116', '#ce1126'),
            de: rows('#000', '#dd0000', '#ffce00'), nl: rows('#ae1c28', '#fff', '#21468b'), ru: rows('#fff', '#0039a6', '#d52b1e'),
            pl: rows('#fff', '#dc143c'), uk: rows('#0057b7', '#ffd700'), hu: rows('#ce2939', '#fff', '#477050'), et: rows('#0072ce', '#000', '#fff'),
            id: rows('#ce1126', '#fff'), hi: rows('#ff9933', '#fff', '#138808'), bg: rows('#fff', '#00966e', '#d62612'), lt: rows('#fdb913', '#006a44', '#c1272d'),
            th: rows('#a51931', '#f4f5f8', '#2d2a4a', '#2d2a4a', '#f4f5f8', '#a51931'), ca: rows('#fcdd09', '#da121a', '#fcdd09', '#da121a', '#fcdd09', '#da121a', '#fcdd09', '#da121a', '#fcdd09'),
            el: rows('#0d5eaf', '#fff', '#0d5eaf', '#fff', '#0d5eaf', '#fff', '#0d5eaf', '#fff', '#0d5eaf'),
            pt: svg('<rect width="30" height="20" fill="#da291c"/><rect width="12" height="20" fill="#046a38"/><circle cx="12" cy="10" r="3.6" fill="#ffe900"/>'),
            'pt-br': svg('<rect width="30" height="20" fill="#009c3b"/><path d="M15 2.5L27 10L15 17.5L3 10Z" fill="#ffdf00"/><circle cx="15" cy="10" r="4" fill="#002776"/>'),
            ja: svg('<rect width="30" height="20" fill="#fff"/><circle cx="15" cy="10" r="6" fill="#bc002d"/>'),
            ko: svg('<rect width="30" height="20" fill="#fff"/><circle cx="15" cy="10" r="5" fill="#cd2e3a"/><path d="M10 10a5 5 0 0 0 10 0a2.5 2.5 0 0 0-5 0a2.5 2.5 0 0 1-5 0" fill="#0047a0"/>'),
            zh: svg('<rect width="30" height="20" fill="#de2910"/><path d="M6 3l1.2 3.6H11L8 8.8l1.1 3.6L6 10.2 2.9 12.4 4 8.8 1 6.6h3.8z" fill="#ffde00"/>'),
            ar: svg('<rect width="30" height="20" fill="#006c35"/><rect x="7" y="8.6" width="16" height="1.8" fill="#fff"/>'),
            tr: svg('<rect width="30" height="20" fill="#e30a17"/><circle cx="12" cy="10" r="5" fill="#fff"/><circle cx="13.4" cy="10" r="4" fill="#e30a17"/><circle cx="18.2" cy="10" r="1.6" fill="#fff"/>'),
            he: svg('<rect width="30" height="20" fill="#fff"/><rect y="2.5" width="30" height="2.6" fill="#0038b8"/><rect y="14.9" width="30" height="2.6" fill="#0038b8"/><path d="M15 6.4l3.1 5.4h-6.2zM15 13.6l-3.1-5.4h6.2z" fill="none" stroke="#0038b8" stroke-width=".9"/>'),
            ms: svg('<rect width="30" height="20" fill="#fff"/>' + [0, 2, 4, 6, 8, 10, 12].map(i => `<rect y="${(i * 20 / 14).toFixed(2)}" width="30" height="1.45" fill="#cc0001"/>`).join('') + '<rect width="15" height="11.4" fill="#010066"/><circle cx="6.5" cy="5.7" r="3.6" fill="#fc0"/><circle cx="7.6" cy="5.7" r="3" fill="#010066"/>'),
            sv: cross('#006aa7', '#fecc00'), fi: cross('#fff', '#002f6c'), da: cross('#c8102e', '#fff'), no: cross('#ba0c2f', '#fff', '#00205b'),
            cs: svg('<rect width="30" height="10" fill="#fff"/><rect y="10" width="30" height="10" fill="#d7141a"/><path d="M0 0L15 10L0 20Z" fill="#11457e"/>'),
            vi: svg('<rect width="30" height="20" fill="#da251d"/><path d="M15 4l1.8 5.2h5.4l-4.4 3.2 1.7 5.2L15 14.4l-4.5 3.2 1.7-5.2-4.4-3.2h5.4z" fill="#ff0"/>')
        };
    })();
    const subtitleLang = lang => {
        const value = String(lang || '').toLowerCase().replace('_', '-').trim();
        if (/^pt-br|^pob\b|brazil|brasil/.test(value)) return 'pt-br';
        const names = { english: 'en', ingles: 'en', inglés: 'en', spanish: 'es', espanol: 'es', español: 'es', castellano: 'es', latino: 'es', french: 'fr', german: 'de',
            italian: 'it', portuguese: 'pt', eng: 'en', spa: 'es', fre: 'fr', fra: 'fr', ita: 'it', ger: 'de', deu: 'de', por: 'pt', ara: 'ar', jpn: 'ja', kor: 'ko',
            chi: 'zh', zho: 'zh', rus: 'ru', tur: 'tr', pol: 'pl', dut: 'nl', nld: 'nl', heb: 'he', hin: 'hi', tha: 'th', vie: 'vi', ind: 'id', may: 'ms', msa: 'ms',
            swe: 'sv', fin: 'fi', dan: 'da', nor: 'no', cze: 'cs', ces: 'cs', gre: 'el', ell: 'el', hun: 'hu', rum: 'ro', ron: 'ro', cat: 'ca', est: 'et', ukr: 'uk', bul: 'bg' };
        return names[value] ?? names[value.split(/[-_ (]/)[0]] ?? value.split(/[-_ ]/)[0] ?? '';
    };
    const flagHtml = lang => flagSvg[lang] ? `<span class="own-flag">${flagSvg[lang]}</span>`
        : `<span class="own-flag own-flag--code">${String(lang || '?').slice(0, 3).toUpperCase().replace(/[^A-Z-]/g, '')}</span>`;
    // SRT o VTT a citas {start, end, text}.
    const parseCues = text => {
        const cues = [];
        const time = value => {
            const m = /(?:(\d+):)?(\d{1,2}):(\d{2})[.,](\d{1,3})/.exec(value);
            return m ? (+(m[1] || 0)) * 3600 + (+m[2]) * 60 + (+m[3]) + (+m[4].padEnd(3, '0')) / 1000 : NaN;
        };
        for (const block of String(text || '').replace(/\r/g, '').split(/\n{2,}/)) {
            const lines = block.split('\n');
            const at = lines.findIndex(line => line.includes('-->'));
            if (at < 0) continue;
            const [from, to] = lines[at].split('-->');
            const start = time(from), end = time(to);
            const body = lines.slice(at + 1).join('\n').replace(/<[^>]+>/g, '').replace(/\{\\[^}]*\}/g, '').trim();
            if (Number.isFinite(start) && Number.isFinite(end) && end > start && body) cues.push({ start, end, text: body });
        }
        return cues;
    };
    // Subtítulos agrupados por idioma (español primero, luego inglés y el resto por nombre); con varios, un submenú.
    function subtitleGroups(entries, current) {
        const groups = new Map();
        for (const entry of entries) {
            const key = entry.lang || 'und';
            if (!groups.has(key)) groups.set(key, []);
            groups.get(key).push(entry);
        }
        const order = key => key === 'es' ? 0 : key === 'en' ? 1 : 2;
        return [...groups.entries()].sort((a, b) => order(a[0]) - order(b[0]) || language(a[0]).localeCompare(language(b[0]), 'es'))
            .map(([key, list]) => list.length === 1 && !list[0].group
                ? { ...list[0], flag: key, label: list[0].single || list[0].label }
                : { flag: key, label: (key === 'und' ? 'Otros' : language(key)) + ' (' + list.length + ')', selected: list.some(item => item.selected), children: list });
    }
    function menuButton(item) {
        const option = document.createElement('button');
        option.type = 'button';
        option.setAttribute('role', item.children ? 'menuitem' : 'menuitemradio');
        if (!item.children) option.setAttribute('aria-checked', String(!!item.selected));
        if (item.children) { option.setAttribute('aria-haspopup', 'true'); option.classList.add('own-menu__group'); if (item.selected) option.classList.add('own-menu__group--on'); }
        if (item.flag) option.insertAdjacentHTML('afterbegin', flagHtml(item.flag));
        const label = document.createElement('span');
        label.textContent = item.label;
        option.append(label);
        return option;
    }

    // native: el hueco del visor aparte, o el marco del servidor (embed).
    function open(data, native, embed) {
        const screen = native.closest('.inline-playback-screen') ?? native.parentElement;
        const section = native.closest('[data-playback-session]');
        current?.destroy(false);

        const root = document.createElement('div');
        root.className = 'own-player';
        const followSkin = () => {
            root.dataset.style = skinOf();
            const accent = getComputedStyle(document.documentElement).getPropertyValue('--accent').trim();
            if (root.dataset.style === 'nocturno' && accent) root.style.setProperty('--accent', accent);
            else root.style.removeProperty('--accent');
        };
        followSkin();
        const skinWatch = new MutationObserver(followSkin);
        skinWatch.observe(document.documentElement, { attributes: true, attributeFilter: ['data-skin', 'data-theme', 'class'] });
        root.tabIndex = -1;
        const title = data.title || (document.querySelector('main h1')?.textContent.trim() || document.querySelector('main img[alt][class*="logo"]')?.alt ||
            document.title || '').split(/\s+[·|–-]\s+StreamHub/i)[0].trim();
        const episode = section?.dataset.playbackEpisode ? `T${section.dataset.playbackSeason} · E${section.dataset.playbackEpisode}` : '';
        root.innerHTML = `
            <video playsinline></video>
            <div class="own-player__shade"></div>
            <div class="own-player__spinner" aria-hidden="true"></div>
            <div class="own-player__top">
                <span class="own-player__kicker">Estás viendo</span>
                <span class="own-player__chip" data-own="chip" role="button" tabindex="0" title="Servidor"><i></i><span data-own-label></span></span>
            </div>
            <div class="own-player__bottom">
                <div class="own-player__title"><strong></strong><span></span></div>
                <div class="own-player__timeline">
                    <span data-own-time>0:00</span>
                    <div class="own-player__bar" role="slider" tabindex="0" aria-label="Posición" aria-valuemin="0">
                        <div class="own-player__buffer"></div><div class="own-player__fill"></div><div class="own-player__knob"></div>
                    </div>
                    <span data-own-duration>0:00</span>
                </div>
                <div class="own-player__controls">
                    <button type="button" data-own="back" aria-label="Retroceder 10 segundos">${icon.back10}</button>
                    <button type="button" data-own="play" class="own-player__main" aria-label="Pausa">${icon.pause}</button>
                    <button type="button" data-own="fwd" aria-label="Avanzar 10 segundos">${icon.fwd10}</button>
                    <button type="button" data-own="prev" aria-label="Capítulo anterior" title="Capítulo anterior" hidden>${icon.prev}</button>
                    <button type="button" data-own="next" aria-label="Capítulo siguiente" title="Capítulo siguiente" hidden>${icon.next}</button>
                    <button type="button" data-own="mute" aria-label="Silenciar">${icon.volume}</button>
                    <span class="own-player__space"></span>
                    <button type="button" data-own="skip" class="own-player__pill own-player__accent" hidden></button>
                    <button type="button" data-own="subs" class="own-player__pill">Subtítulos</button>
                    <button type="button" data-own="audio" class="own-player__pill">Audio</button>
                    <button type="button" data-own="full" aria-label="Pantalla completa">${icon.full}</button>
                </div>
            </div>
            <div class="own-player__menu" role="menu" hidden></div>`;
        root.querySelector('.own-player__title strong').textContent = title;
        root.querySelector('.own-player__title span').textContent = episode;
        root.querySelector('[data-own-label]').textContent = data.label || 'StreamHub';
        screen.append(root);

        const video = root.querySelector('video');
        const bar = root.querySelector('.own-player__bar');
        const menu = root.querySelector('.own-player__menu');
        const button = name => root.querySelector(`[data-own="${name}"]`);
        let dashPlayer, hls, started = false, failed = false, closed = false, idle, lastReport = 0, lastSeconds = 0, startTimer, recovered = 0;

        const report = force => {
            if (!started || !Number.isFinite(video.duration) || video.duration <= 0) return;
            const now = Date.now();
            if (!force && now - lastReport < 4000) return;
            lastReport = now;
            window.streamHubPlaybackProgress?.reportNative(native, {
                seconds: video.currentTime, duration: video.duration, paused: video.paused, ended: video.ended, rate: video.playbackRate
            });
        };
        const fail = reason => {
            if (failed || closed) return;
            failed = true;
            lastFailure = { reason: String(reason), src: data.src, at: Date.now() };
            console.warn('Reproductor de StreamHub: vuelve al servidor (' + reason + ')');
            const seconds = started ? video.currentTime : (data.start || 0);
            destroy(false);
            if (embed) restoreFrame(native, true, seconds);
            else send({ kind: 'streamhub-own-failed', provider: data.provider, selection: data.selection, seconds, reason: String(reason || 'error') });
        };
        const destroy = (notify, silent) => {
            if (closed) return;
            closed = true;
            clearTimeout(startTimer); clearTimeout(idle); clearInterval(watch);
            // silent: el marco ya es de otro episodio y el minuto no debe guardarse en él.
            if (!silent) report(true);
            try { hls?.destroy(); } catch { }
            try { dashPlayer?.reset(); } catch { }
            if (dashPlayer) dashRelay = null;
            skinWatch.disconnect();
            clearInterval(auto.timer);
            try { clearInterval(hubPoll); } catch { }
            video.removeAttribute('src');
            try { video.load(); } catch { }
            if (document.fullscreenElement === root) document.exitFullscreen().catch(() => { });
            root.remove();
            if (current?.root === root) current = undefined;
            if (notify && !embed) send({ kind: 'streamhub-own-closed', provider: data.provider, selection: data.selection });
        };
        const watch = setInterval(() => { if (!native.isConnected) destroy(false); }, 500);
        current = { root, destroy, data, frame: embed ? native : null };

        // Controles: se esconden a los 3 s sin mover el ratón mientras reproduce.
        const wake = () => {
            root.classList.add('own-player--awake');
            clearTimeout(idle);
            idle = setTimeout(() => { if (!video.paused && menu.hidden) root.classList.remove('own-player--awake'); }, 3000);
        };
        root.addEventListener('mousemove', wake);
        root.addEventListener('focusin', wake);
        wake();

        const toggle = () => video.paused ? video.play().catch(() => { }) : video.pause();
        const seek = delta => { if (Number.isFinite(video.duration)) video.currentTime = Math.max(0, Math.min(video.duration - 1, video.currentTime + delta)); wake(); };
        const fraction = event => { const r = bar.getBoundingClientRect(); return Math.max(0, Math.min(1, (event.clientX - r.left) / r.width)); };
        bar.addEventListener('pointerdown', event => {
            if (!Number.isFinite(video.duration)) return;
            bar.setPointerCapture(event.pointerId);
            const move = e => { video.currentTime = fraction(e) * video.duration; };
            move(event);
            const up = () => { bar.removeEventListener('pointermove', move); bar.removeEventListener('pointerup', up); };
            bar.addEventListener('pointermove', move);
            bar.addEventListener('pointerup', up);
        });
        bar.addEventListener('keydown', event => {
            if (event.key === 'ArrowLeft') { seek(-10); event.preventDefault(); event.stopPropagation(); }
            if (event.key === 'ArrowRight') { seek(10); event.preventDefault(); event.stopPropagation(); }
        });
        // Con el dedo, el primer toque solo enseña los controles (como en cualquier reproductor de móvil).
        let lastPointer = 'mouse', wasAwake = true;
        root.addEventListener('pointerdown', event => { lastPointer = event.pointerType || 'mouse'; wasAwake = root.classList.contains('own-player--awake'); }, true);
        video.addEventListener('click', () => {
            if (lastPointer === 'touch' && !wasAwake) { wake(); return; }
            toggle(); wake();
        });
        video.addEventListener('dblclick', () => button('full').click());
        root.addEventListener('keydown', event => {
            if (event.target.closest('button, [role="slider"]') && event.key !== 'Escape') return;
            if (event.key === ' ' || event.key === 'k') { toggle(); event.preventDefault(); }
            else if (event.key === 'f') button('full').click();
            else if (event.key === 'm') button('mute').click();
            else if (event.key === 'g' || event.key === 'G') nudge(-0.5);
            else if (event.key === 'h' || event.key === 'H') nudge(0.5);
            else if (event.key === 'Escape' && !menu.hidden) { menu.hidden = true; event.preventDefault(); }
        });

        button('play').onclick = toggle;
        button('back').onclick = () => seek(-10);
        button('fwd').onclick = () => seek(10);
        button('mute').onclick = () => { video.muted = !video.muted; };
        // Sin pantalla completa de elementos (iPhone), la del vídeo; el anfitrión puede llevarla él (giro de pantalla…).
        button('full').onclick = () => {
            if (host.fullscreen?.(root, video)) return;
            if (document.fullscreenElement === root) document.exitFullscreen().catch(() => { });
            else if (root.requestFullscreen) root.requestFullscreen().catch(() => video.webkitEnterFullscreen?.());
            else if (root.webkitRequestFullscreen) root.webkitRequestFullscreen();
            else video.webkitEnterFullscreen?.();
        };

        // Menús: subtítulos y audio del servidor (pistas del .m3u8) .
        const showMenu = (anchor, heading, items, parent, keep) => {
            if (!parent && !keep && !menu.hidden && menu.dataset.for === anchor.dataset.own) { menu.hidden = true; return; }
            menu.dataset.for = anchor.dataset.own;
            menu.replaceChildren();
            if (parent) {
                const back = document.createElement('button');
                back.type = 'button';
                back.className = 'own-menu__back';
                back.textContent = '‹ ' + heading;
                back.onclick = event => { event.stopPropagation(); showMenu(anchor, parent.heading, parent.items, parent.parent, true); };
                menu.append(back);
            } else {
                const head = document.createElement('p');
                head.textContent = heading;
                menu.append(head);
            }
            for (const item of items) {
                const option = menuButton(item);
                option.onclick = event => {
                    event.stopPropagation();
                    if (item.children) { showMenu(anchor, item.label.replace(/ \(\d+\)$/, ''), item.children, { heading, items, parent }); return; }
                    if (item.stay) { item.choose(); const again = item.stay(); showMenu(anchor, again.heading, again.items, parent, true); wake(); return; }
                    item.choose(); menu.hidden = true; wake(); anchor.focus();
                };
                menu.append(option);
            }
            menu.hidden = false;
            (menu.querySelector('[aria-checked="true"], .own-menu__group--on') ?? menu.querySelector('button'))?.focus();
        };
        const subtitleTracks = () => hls ? hls.subtitleTracks.map((t, i) => ({ i, lang: t.lang, name: t.name })) : [];
        const audioTracks = () => hls ? hls.audioTracks.map((t, i) => ({ i, lang: t.lang, name: t.name })) : [];
        // Audios de otras fuentes del servidor (Koddo: «Coral» en, es, hi, it…): se ofrecen en el menú «Audio» y, al
        // elegir uno, el reproductor cambia a esa fuente en el mismo minuto con esa pista. Si falla, vuelve a la anterior.
        let otherAudio = [], wantedLang = null, previousSource = null, hlsLibrary = null;
        const langNames = { english: 'en', ingles: 'en', spanish: 'es', espanol: 'es', castellano: 'es', latino: 'es', french: 'fr', frances: 'fr',
            italian: 'it', italiano: 'it', german: 'de', aleman: 'de', portuguese: 'pt', portugues: 'pt', hindi: 'hi', japanese: 'ja', japones: 'ja',
            korean: 'ko', russian: 'ru', eng: 'en', spa: 'es', fre: 'fr', fra: 'fr', ita: 'it', ger: 'de', deu: 'de', por: 'pt', hin: 'hi', jpn: 'ja', kor: 'ko', rus: 'ru', arabic: 'ar', turkish: 'tr', polish: 'pl', dutch: 'nl', chinese: 'zh', tamil: 'ta', telugu: 'te' };
        const baseLang = lang => {
            const key = String(lang || '').toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '').trim();
            return langNames[key] ?? key.split(/[-_ ]/)[0];
        };
        const learnSources = async () => {
            const list = await relaySources(native, data.origin);
            if (!list || !Array.isArray(list.sources)) return;
            const have = new Set(audioTracks().map(t => baseLang(t.lang || t.name)));
            const best = new Map();
            for (const source of list.sources) {
                if (source?.type !== 'hls' || !/^https:\/\//.test(source.url || '') || source.url === data.original) continue;
                for (const lang of source.languages || []) {
                    const key = baseLang(lang);
                    if (!key || have.has(key)) continue;
                    const old = best.get(key);
                    const score = (source.direct ? 10000 : 0) + (source.maxQuality || source.quality?.vertical_equivalent || 0);
                    if (!old || score > old.score) best.set(key, { lang: key, url: source.url, label: String(source.label || '').replace(/[^\p{L}\p{N} ]/gu, '').trim(), score });
                }
            }
            otherAudio = [...best.values()].sort((a, b) => (spanish({ lang: b.lang }) ? 1 : 0) - (spanish({ lang: a.lang }) ? 1 : 0));
            refreshLabels();
        };
        // Solo los idiomas que la fuente actual no tiene ya.
        const extraAudio = () => {
            const have = new Set(audioTracks().map(t => baseLang(t.lang || t.name)));
            return otherAudio.filter(t => !have.has(t.lang));
        };
        const applyWanted = () => {
            if (!wantedLang || !hls) return;
            const wanted = audioTracks().find(t => baseLang(t.lang || t.name) === wantedLang);
            if (wanted && hls.audioTrack !== wanted.i) hls.audioTrack = wanted.i;
            refreshLabels();
        };
        const switchSource = entry => {
            if (!hlsLibrary || !hls) return;
            previousSource = { url: data.original, lang: baseLang(audioTracks()[hls.audioTrack]?.lang) };
            resumeAt = video.currentTime;
            wantedLang = entry.lang;
            data.original = entry.url;
            otherAudio = otherAudio.filter(other => other !== entry);
            try { hls.destroy(); } catch { }
            startHls(hlsLibrary, true);
        };
        // «Español (traducción automática)» (índice -2): los subtítulos ingleses del servidor, traducidos por el traductor
        // local de StreamHub a medida que llegan (primero los de alrededor del minuto actual) y pintados por encima.
        const englishTrack = () => subtitleTracks().find(t => /^(en|eng)\b/i.test(t.lang || '') || /^english|ingl/i.test(t.name || ''));
        // Subtítulos del catálogo de la página del servidor (Koddo): los mismos que su reproductor, con su idioma y su nombre.
        const cat = { items: [], on: false, index: -1, cues: [], origin: '', tries: 0 };
        const catalogEnglish = () => cat.items.findIndex(item => item.lang === 'en' && !item.hi) >= 0
            ? cat.items.findIndex(item => item.lang === 'en' && !item.hi) : cat.items.findIndex(item => item.lang === 'en');
        const english = () => englishTrack() || (catalogEnglish() >= 0 ? { catalog: catalogEnglish() } : null);
        const loadCatalogCues = async index => {
            const item = cat.items[index];
            if (!item) return [];
            if (item.cues) return item.cues;
            try {
                const result = await relayFetch(native, cat.origin, item.url, null, 20000);
                if (result.status < 200 || result.status >= 300) return [];
                item.cues = parseCues(decodeText(result.buffer));
            } catch { item.cues = []; }
            return item.cues;
        };
        const learnCatalog = async () => {
            if (closed || cat.items.length || !embed || cat.tries++ > 12) return;
            const found = await relaySubCatalog(native);
            const list = Array.isArray(found?.list?.subtitles) ? found.list.subtitles : null;
            if (!list?.length) { setTimeout(learnCatalog, 3000); return; }
            let base;
            try { base = new URL(found.url); } catch { return; }
            cat.origin = found.origin;
            const counts = {};
            cat.items = list.filter(item => typeof item?.t === 'string' && item.t.length < 2000).slice(0, 200).map(item => {
                const lang = subtitleLang(item.lang);
                counts[lang] = (counts[lang] || 0) + 1;
                return {
                    lang, hi: item.m === 'hi',
                    name: String(item.n || '').replace(/\.(srt|vtt|ass|ssa|sub)$/i, '').replace(/[._]+/g, ' ').trim().slice(0, 70) || language(lang) + ' ' + counts[lang],
                    url: new URL('/subtitles/proxy?t=' + encodeURIComponent(item.t), base).href, cues: null
                };
            });
            // Si StreamHub había puesto los suyos solo, se cambian por los del servidor (los mismos que su página).
            if (!userChose && hub.on && cat.items.some(item => item.lang === 'es')) hub.on = false;
            refreshLabels();
            maybeHub();
        };
        setTimeout(learnCatalog, 1500);
        const auto = { on: false, ready: false, map: new Map(), busy: false, timer: 0, cues: null };
        fetch('/api/reproductor/traducir', { cache: 'no-store' }).then(r => { auto.ready = r.status === 204; refreshLabels(); }, () => { });
        const cueBox = document.createElement('div');
        cueBox.className = 'own-player__cue';
        cueBox.hidden = true;
        root.querySelector('.own-player__shade')?.after(cueBox);
        const plain = cue => String(cue.text || '').replace(/<[^>]+>/g, '').replace(/\s+/g, ' ').trim();
        const cueKey = cue => cue.startTime.toFixed(2) + '|' + plain(cue);
        const sourceTrack = () => [...video.textTracks].find(track => /subtitles|captions/.test(track.kind) && track.mode === 'hidden');
        // Lo que se traduce: la pista inglesa del .m3u8 o, si no hay, el inglés del catálogo de la página.
        const autoSource = () => auto.cues ?? [...(sourceTrack()?.cues || [])];
        const translateStep = async () => {
            const source = autoSource();
            if (!auto.on || auto.busy || !source.length) return;
            const now = video.currentTime;
            const pending = source.filter(cue => cue.endTime >= now - 5 && plain(cue) && !auto.map.has(cueKey(cue)))
                .sort((a, b) => a.startTime - b.startTime).slice(0, 60);
            if (!pending.length) return;
            auto.busy = true;
            try {
                const response = await fetch('/api/reproductor/traducir', {
                    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(pending.map(plain))
                });
                if (response.ok) (await response.json()).forEach((text, i) => auto.map.set(cueKey(pending[i]), String(text)));
            } catch { }
            finally { auto.busy = false; }
        };
        // «Español (StreamHub)» (índice -3): los subtítulos que StreamHub encuentra para el título (OpenSubtitles, SubDL o su
        // traducción local), los mismos de la ficha. Van también con los .mp4, que no traen pistas.
        const hub = { on: false, cues: [], raw: null, label: '', wanted: false };
        let userChose = false;
        // Sincronización de los subtítulos de StreamHub (Koddo para otro servidor, OpenSubtitles…): están hechos para otra copia
        // del vídeo (otro corte, logos al principio o 25 imágenes/s frente a 23,976). Se ajustan a mano (menú, teclas G/H) o con la
        // voz: el escritorio lee el audio de dos trozos con diálogo de la mitad de la película y aquí se busca el mejor encaje.
        // Se recuerda por servidor, título y subtítulo.
        const sync = { shift: 0, rate: 1, auto: '', key: '', busy: false, notice: '', noticeUntil: 0, id: 0 };
        const syncKey = () => 'streamhub-subs-sync|' + data.provider + '|' + location.pathname + '|' + (section?.dataset.playbackEpisode ? section.dataset.playbackSeason + 'x' + section.dataset.playbackEpisode : '') + '|' + (koddoSubtitles().active || hub.label);
        const secondsText = value => (value >= 0 ? '+' : '−') + Math.abs(value).toFixed(1).replace('.', ',') + ' s';
        const notify = text => { sync.notice = text; sync.noticeUntil = Date.now() + 2500; paintCue(); setTimeout(paintCue, 2600); };
        const saveSync = () => { try { localStorage.setItem(sync.key, JSON.stringify({ shift: sync.shift, rate: sync.rate, auto: sync.auto })); } catch { } };
        const loadSync = () => {
            const key = syncKey();
            if (key === sync.key) return;
            sync.key = key;
            let saved = null;
            try { saved = JSON.parse(localStorage.getItem(key) || 'null'); } catch { }
            sync.shift = Number.isFinite(saved?.shift) ? saved.shift : 0;
            sync.rate = Number.isFinite(saved?.rate) && saved.rate > 0.9 && saved.rate < 1.1 ? saved.rate : 1;
            sync.auto = typeof saved?.auto === 'string' ? saved.auto : '';
        };
        const nudge = delta => {
            if (!hub.on) return;
            sync.shift = Math.round((sync.shift + delta) * 100) / 100;
            sync.auto = sync.auto || 'mano';
            saveSync();
            notify('Subtítulos ' + secondsText(sync.shift));
        };
        // El escritorio escucha la voz (ffmpeg + whisper, SubtitleSpeechSync.cs) y devuelve la velocidad y el desfase: un trozo de
        // la mitad y después dos más donde estos subtítulos dicen que hay diálogo.
        const autoSync = force => {
            if (sync.busy || !speechReady() || !hub.on || hub.cues.length < 40 || !Number.isFinite(video.duration) || video.duration < 900) return;
            if (!force && sync.auto) return;
            sync.busy = true;
            sync.id = Math.floor(Math.random() * 1e9);
            if (force) notify('Sincronizando con la voz…');
            const cues = hub.cues.map(cue => [Math.round(cue.start * 100) / 100, Math.round(cue.end * 100) / 100]);
            // Con el «visor por detrás», ffmpeg pide cada trozo por la página del servidor (current.speechFetch).
            const relay = current.relayed && /^https:/.test(data.original || '') ? data.original : '';
            send({ kind: 'streamhub-own-speech', provider: data.provider, selection: data.selection, src: data.src, id: sync.id, cues, relay });
            setTimeout(() => { if (sync.busy) { sync.busy = false; if (force) notify('No se pudo sincronizar con la voz'); } }, 600000);
        };
        current.speechFetch = message => {
            const reply = (status, url, b64) => send({ kind: 'streamhub-own-speech-bytes', rid: message.rid, status, url, b64 });
            if (!current.relayed || typeof message.url !== 'string') { reply(0, '', ''); return; }
            relayFetch(native, data.origin, message.url, typeof message.range === 'string' ? message.range : null, 40000).then(result => {
                const bytes = new Uint8Array(result.buffer || new ArrayBuffer(0));
                let binary = '';
                for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
                reply(result.status || 0, result.url || message.url, btoa(binary));
            }, () => reply(0, '', ''));
        };
        current.speech = message => {
            if (message.id !== sync.id || !sync.busy) return;
            sync.busy = false;
            const found = message.ok && Number.isFinite(message.rate) && Number.isFinite(message.shift) ? { rate: message.rate, shift: message.shift } : null;
            if (!found) { /* solo esta vez: la próxima se vuelve a probar */ if (sync.auto !== 'mano') sync.auto = 'no'; notify('No se pudieron sincronizar solos: ajústalos en Subtítulos'); return; }
            sync.shift = found.shift;
            sync.rate = found.rate;
            sync.auto = 'voz';
            saveSync();
            notify(found.shift === 0 && found.rate === 1 ? 'Subtítulos sincronizados' : 'Subtítulos sincronizados con la voz (' + secondsText(found.shift) + (found.rate !== 1 ? ', otra velocidad' : '') + ')');
        };
        const hubHost = () => (native.closest('[data-playback-session]') || document).querySelector('[data-embed-subtitles]') ||
            document.querySelector('[data-embed-subtitles]');
        const paintCue = () => {
            let text = '';
            const now = video.currentTime;
            if (hub.on) {
                text = hub.cues.filter(cue => cue.start * sync.rate + sync.shift <= now && cue.end * sync.rate + sync.shift > now).map(cue => cue.text).join('\n');
            } else if (cat.on) {
                text = cat.cues.filter(cue => cue.start <= now && cue.end > now).map(cue => cue.text).join('\n');
            } else if (auto.on) {
                text = autoSource().filter(cue => cue.startTime <= now && cue.endTime > now).map(cue => auto.map.get(cueKey(cue))).filter(Boolean).join('\n');
            }
            if (sync.notice && Date.now() < sync.noticeUntil) text = sync.notice;
            cueBox.hidden = !text;
            if (cueBox.textContent !== text) cueBox.textContent = text;
            // Con los controles a la vista, los subtítulos suben por encima de ellos (si no, la barra los tapa).
            const panel = root.querySelector('.own-player__bottom');
            const lift = root.classList.contains('own-player--awake') && panel ? Math.max(0, root.clientHeight - panel.offsetTop + 12) : 0;
            const bottom = lift ? lift + 'px' : '';
            if (cueBox.style.bottom !== bottom) cueBox.style.bottom = bottom;
        };
        const setAuto = on => {
            auto.on = on;
            clearInterval(auto.timer);
            if (auto.on || hub.on || cat.on) auto.timer = setInterval(() => { if (auto.on) translateStep(); paintCue(); }, 250);
            paintCue();
        };
        // user: lo eligió la persona (menú o mando); entonces StreamHub ya no cambia los subtítulos por su cuenta.
        const chooseSubtitle = async (index, user) => {
            if (user) userChose = true;
            hub.on = index === -3 && hub.cues.length > 0;
            if (index === -3 && !hub.on) index = -1;
            // Del catálogo de la página (índice -10 - n): se descargan por el marco del servidor al elegirlos.
            const catIndex = index <= -10 ? -10 - index : -1;
            cat.on = false;
            if (catIndex >= 0) {
                const cues = await loadCatalogCues(catIndex);
                if (closed) return;
                cat.on = cues.length > 0;
                cat.index = catIndex;
                cat.cues = cues;
                if (!cat.on) index = -1;
            }
            const source = index === -2 ? english() : null;
            if (index === -2 && !(source && auto.ready)) index = -1;
            auto.cues = null;
            if (source?.catalog !== undefined) {
                auto.cues = (await loadCatalogCues(source.catalog)).map(cue => ({ startTime: cue.start, endTime: cue.end, text: cue.text }));
                if (closed) return;
            }
            if (hls) {
                hls.subtitleTrack = source && source.i !== undefined ? source.i : Math.max(-1, index);
                hls.subtitleDisplay = index >= 0;
            }
            setAuto(!!source);
            const track = index >= 0 ? subtitleTracks()[index] : null;
            const item = cat.on ? cat.items[cat.index] : null;
            localStorage.setItem(subtitleKey, source || hub.on ? 'es-auto' : item ? item.lang : track ? (track.lang || track.name) : 'no');
            refreshLabels();
        };
        // Español automático: si la persona no ha elegido nada, ni el audio ni los subtítulos del servidor están ya en
        // español, se ponen los de StreamHub en cuanto los tiene (también en lugar de la traducción automática).
        // Primero los españoles del propio servidor (los mismos que su página); si no tiene, los de StreamHub.
        const maybeHub = () => {
            if (userChose || hub.on || cat.on || closed) return;
            const audio = hls ? audioTracks()[hls.audioTrack] : null;
            if (audio && spanish(audio)) return;
            const sub = hls && hls.subtitleDisplay ? subtitleTracks()[hls.subtitleTrack] : null;
            if (sub && spanish(sub)) return;
            const serverSpanish = cat.items.findIndex(item => item.lang === 'es' && !item.hi);
            const anySpanish = serverSpanish >= 0 ? serverSpanish : cat.items.findIndex(item => item.lang === 'es');
            if (anySpanish >= 0) { chooseSubtitle(-10 - anySpanish); return; }
            if (hub.cues.length) chooseSubtitle(-3);
        };
        const readHub = () => {
            const host = hubHost();
            const raw = host?.getAttribute('data-embed-subtitles') || '';
            if (raw === hub.raw) return;
            hub.raw = raw;
            try {
                hub.cues = raw ? JSON.parse(raw).filter(cue => Number.isFinite(cue?.start) && Number.isFinite(cue?.end))
                    .map(cue => ({ start: cue.start, end: cue.end, text: String(cue.text || '').replace(/<[^>]+>/g, '').trim() })) : [];
            } catch { hub.cues = []; }
            hub.label = (host?.getAttribute('data-subtitle-label') || '').replace(/^Subtítulos de /, '');
            loadSync();
            if (hub.cues.length) setTimeout(() => { if (hub.on) autoSync(false); }, 4000);
            if (!hub.cues.length && hub.on) chooseSubtitle(-1);
            // Pedidos desde el menú («Añadir subtítulos» u otra versión): se ponen en cuanto llegan.
            if (hub.wanted && hub.cues.length) { hub.wanted = false; chooseSubtitle(-3, true); }
            maybeHub();
            refreshLabels();
        };
        const hubPoll = setInterval(readHub, 1000);
        // Los de StreamHub (OpenSubtitles, SubDL, Gestdown o su traducción local) se llaman siempre «Español - StreamHub».
        const hubName = () => 'Español - StreamHub';
        const refreshLabels = () => {
            const subs = subtitleTracks(), audio = audioTracks();
            const sub = hls && hls.subtitleDisplay ? subs[hls.subtitleTrack] : null;
            button('subs').hidden = subs.length === 0 && !hub.cues.length && !cat.items.length && !koddoSubtitles().list.length && !subtitleHost();
            button('audio').hidden = audio.length + extraAudio().length < 2;
            const state = subtitleHost()?.dataset.subtitleState || '';
            button('subs').textContent = 'Subtítulos: ' + (hub.wanted && state === 'buscando' ? 'buscando…' :
                hub.wanted && state.startsWith('nada') ? (/descargas/.test(state) ? 'sin descargas hoy' : 'no encontrados') :
                hub.on ? (koddoSubtitles().active === 'auto' ? 'Español (automático)' : koddoSubtitles().active !== '' ? language(koddoSubtitles().list.find(x => String(x.i) === koddoSubtitles().active)?.lang || 'es') : 'Español - StreamHub') : auto.on ? 'Español (automático)' : cat.on ? language(cat.items[cat.index]?.lang) : sub ? language(sub.lang || sub.name) : 'No');
            if ((subs.length || cat.items.length) && (english() && auto.ready || cat.items.length)) button('subs').hidden = false;
            const a = audio[hls?.audioTrack ?? -1];
            button('audio').textContent = 'Audio' + (a ? ': ' + trackLabel(a) : '');
        };
        // Para el mando del móvil: subtítulos y audios del servidor («pistaN», «audioN»).
        const trackLabel = t => t.lang && t.lang !== 'und' ? language(t.lang) : t.name || 'Pista';
        current.tracks = () => hls || hub.cues.length || cat.items.length || koddoSubtitles().list.length ? {
            activos: hub.on || auto.on || cat.on || !!hls?.subtitleDisplay && hls.subtitleTrack >= 0,
            propio: true, ajuste: hub.on ? syncLabel().slice(0, 80) : null,
            pistas: [
                ...(hub.cues.length ? [{ valor: 'pista-streamhub', etiqueta: hubName().slice(0, 110), actual: hub.on }] : []),
                ...(english() && auto.ready ? [{ valor: 'pista-auto', etiqueta: 'Español (traducción automática)', actual: auto.on }] : []),
                ...(cat.items.length ? [] : koddoSubtitles().list.slice(0, 120).map(item => ({ valor: 'kd' + item.i, etiqueta: (language(item.lang) + (item.name ? ' · ' + item.name : '') + (item.hi ? ' · para sordos' : '')).slice(0, 110), actual: hub.on && koddoSubtitles().active === String(item.i) }))),
                ...cat.items.slice(0, 120).map((item, i) => ({ valor: 'cat' + i, etiqueta: (language(item.lang) + ' · ' + item.name + (item.hi ? ' · para sordos' : '')).slice(0, 110), actual: cat.on && cat.index === i })),
                ...(hls ? subtitleTracks().slice(0, 120).map(t => ({ valor: 'pista' + t.i, etiqueta: trackLabel(t).slice(0, 110), actual: !auto.on && !hub.on && !cat.on && hls.subtitleDisplay && hls.subtitleTrack === t.i })) : [])
            ],
            audios: [...audioTracks().slice(0, 10).map(t => ({ valor: 'audio' + t.i, etiqueta: trackLabel(t).slice(0, 110), actual: hls?.audioTrack === t.i })),
                ...extraAudio().slice(0, 8).map((t, i) => ({ valor: 'fuente' + i, etiqueta: (language(t.lang) + (t.label ? ' (fuente ' + t.label + ')' : '')).slice(0, 110), actual: false }))]
        } : null;
        current.setSubtitle = value => {
            if (value === 'no') { chooseSubtitle(-1, true); return true; }
            if (value === 'pista-streamhub') { chooseSubtitle(-3, true); return hub.on; }
            if (value === 'pista-auto') { chooseSubtitle(-2, true); return true; }
            const koddoIndex = /^kd(\d{1,3})$/.exec(value ?? '')?.[1];
            if (koddoIndex !== undefined) { if (requestSubtitles('koddo', koddoIndex)) { hub.wanted = true; hub.raw = null; return true; } return false; }
            const catalogIndex = /^cat(\d{1,3})$/.exec(value ?? '')?.[1];
            if (catalogIndex !== undefined) { if (!cat.items[+catalogIndex]) return false; chooseSubtitle(-10 - +catalogIndex, true); return true; }
            const index = /^pista(\d{1,3})$/.exec(value ?? '')?.[1];
            if (index === undefined || !subtitleTracks()[+index]) return false;
            chooseSubtitle(+index, true);
            return true;
        };
        current.setAudio = value => {
            const other = /^fuente(\d)$/.exec(value ?? '')?.[1];
            if (other !== undefined) { const entry = extraAudio()[+other]; if (!entry) return false; switchSource(entry); return true; }
            const index = /^audio(\d)$/.exec(value ?? '')?.[1];
            if (index === undefined || !hls || !audioTracks()[+index]) return false;
            wantedLang = null;
            hls.audioTrack = +index;
            refreshLabels();
            return true;
        };
        // Retransmisión a la tele: la tele (o la captura del directo) usa este vídeo, las líneas que se ven (con la sincronización
        // ya aplicada) y las mismas órdenes del menú («antes»/«después» mueven los de StreamHub, «voz» los sincroniza).
        video.dataset.streamhubOwn = '1';
        current.subtitleOrder = value => {
            if (value === 'antes' || value === 'despues') { if (!hub.on) return false; nudge(value === 'antes' ? -0.5 : 0.5); return true; }
            if (value === 'normal') { if (!hub.on) return false; sync.shift = 0; sync.rate = 1; sync.auto = 'mano'; saveSync(); return false; }
            if (value === 'voz') { autoSync(true); return true; }
            if (value === 'no' || value === 'propios-no') { chooseSubtitle(-1, true); return true; }
            if (value === 'si') { if (hub.cues.length) chooseSubtitle(-3, true); else maybeHub(); return true; }
            if (value === 'propios-es' || value === 'propios-en') {
                // «Español» al empezar (Ajustes de la tele): si ya hay español puesto (del servidor, Koddo o StreamHub), se deja.
                const spanishOn = () => hub.on || auto.on || cat.on && cat.items[cat.index]?.lang === 'es' ||
                    !!showingTrack() && spanish(subtitleTracks()[hls.subtitleTrack] || {});
                if (value === 'propios-es') {
                    if (spanishOn()) return true;
                    // El español del propio servidor va primero (como en el PC): se carga aparte.
                    const serverSpanish = cat.items.findIndex(item => item.lang === 'es' && !item.hi);
                    if (serverSpanish >= 0) { chooseSubtitle(-10 - serverSpanish, true); return true; }
                }
                if (value === 'propios-es' && hub.cues.length) { chooseSubtitle(-3, true); return true; }
                if (requestSubtitles('streamhub', '')) { hub.wanted = true; hub.raw = null; }
                return true;
            }
            return current.setSubtitle(value);
        };
        current.teleCues = () => {
            const list = hub.on ? hub.cues.map(cue => [cue.start * sync.rate + sync.shift, cue.end * sync.rate + sync.shift, cue.text])
                : cat.on ? cat.cues.map(cue => [cue.start, cue.end, cue.text])
                : auto.on ? autoSource().map(cue => [cue.startTime, cue.endTime, auto.map.get(cueKey(cue)) || '']).filter(cue => cue[2])
                : showingTrack() ? [...(showingTrack().cues || [])].map(cue => [cue.startTime, cue.endTime, plain(cue)])
                : [];
            return list;
        };
        // Los del servidor por hls.js los pinta el navegador (pista «showing»), no la caja de StreamHub.
        const showingTrack = () => hls && hls.subtitleDisplay && hls.subtitleTrack >= 0 && !hub.on && !cat.on && !auto.on
            ? [...video.textTracks].find(track => /subtitles|captions/.test(track.kind) && track.mode === 'showing') : null;
        current.cueText = () => {
            const shown = showingTrack();
            if (shown) return [...(shown.activeCues || [])].map(plain).join('\n');
            return cueBox.hidden || (sync.notice && Date.now() < sync.noticeUntil) ? '' : cueBox.textContent;
        };
        const syncLabel = () => 'Sincronizar: ' + (sync.busy ? 'escuchando…' : secondsText(sync.shift) + (sync.rate !== 1 ? ' · otra velocidad' : '') +
            (sync.auto === 'voz' ? ' · por la voz' : ''));
        const syncItems = () => {
            const again = () => ({ heading: syncLabel(), items: syncItems() });
            return [
                { label: 'Adelantar 0,5 s (G)', selected: false, choose: () => nudge(-0.5), stay: again },
                { label: 'Retrasar 0,5 s (H)', selected: false, choose: () => nudge(0.5), stay: again },
                { label: 'Adelantar 2 s', selected: false, choose: () => nudge(-2), stay: again },
                { label: 'Retrasar 2 s', selected: false, choose: () => nudge(2), stay: again },
                ...(speechReady() ? [{ label: 'Sincronizar con la voz', selected: sync.auto === 'voz', choose: () => autoSync(true) }] : []),
                { label: 'Sin ajuste', selected: sync.shift === 0 && sync.rate === 1, choose: () => { sync.shift = 0; sync.rate = 1; sync.auto = 'mano'; saveSync(); notify('Subtítulos sin ajuste'); } }
            ];
        };
        const syncMenu = () => ({ label: syncLabel(), selected: false, children: syncItems() });
        // Menú: «Desactivados», «Español - StreamHub» (con sus otras versiones o «Añadir…») y los del servidor por idioma,
        // con su bandera; un idioma con varios abre su lista (Koddo: decenas en inglés).
        button('subs').onclick = () => {
            const ask = (action, value) => () => { if (requestSubtitles(action, value)) { hub.wanted = true; hub.raw = null; } refreshLabels(); };
            const koddo = cat.items.length ? { list: [], active: '' } : koddoSubtitles();
            // Los de StreamHub son de Koddo (su catálogo) o de los proveedores («Español - StreamHub»).
            const hubKoddo = hub.cues.length && koddo.active !== '';
            const extras = subtitleExtras(hub.cues.length > 0 && !hubKoddo).map(item => ({ label: item.label, selected: false, choose: ask(item.action, item.value) }));
            const ours = hub.cues.length && !hubKoddo
                ? (extras.length ? [{ flag: 'es', label: hubName(), selected: hub.on, children: [{ label: hubName() + (hub.label ? ' · ' + hub.label.replace(/^Español · /, '') : ''), selected: hub.on, choose: () => chooseSubtitle(-3, true) }, ...extras] }]
                    : [{ flag: 'es', label: hubName(), selected: hub.on, choose: () => chooseSubtitle(-3, true) }])
                : hubKoddo ? [{ flag: 'es', label: hubName(), selected: false, choose: ask('streamhub', '') }]
                : extras.map(item => ({ ...item, flag: 'es', label: item.label.replace(/subtítulos en español/, 'Español - StreamHub') }));
            const koddoEnglish = koddo.list.some(item => subtitleLang(item.lang) === 'en');
            const server = [
                ...(english() && auto.ready ? [{ lang: 'es', label: 'Traducción automática del inglés', single: 'Español (traducción automática)', selected: auto.on, choose: () => chooseSubtitle(-2, true) }]
                    : koddoEnglish ? [{ lang: 'es', label: 'Traducción automática del inglés', single: 'Español (traducción automática)', selected: hub.on && koddo.active === 'auto', choose: ask('koddo', 'auto') }] : []),
                ...koddo.list.map(item => ({ lang: subtitleLang(item.lang), label: (item.name || language(item.lang)) + (item.hi ? ' · para sordos' : ''),
                    single: language(item.lang) + (item.hi ? ' (para sordos)' : ''), selected: hub.on && koddo.active === String(item.i), choose: ask('koddo', String(item.i)) })),
                ...cat.items.map((item, i) => ({ lang: item.lang, label: item.name + (item.hi ? ' · para sordos' : ''), single: language(item.lang) + (item.hi ? ' (para sordos)' : ''),
                    selected: cat.on && cat.index === i, choose: () => chooseSubtitle(-10 - i, true) })),
                // Con catálogo, las pistas del vídeo de esos idiomas son las mismas: se enseñan solo las del catálogo, como su página.
                // Los propios del servidor van con su vídeo (sincronizados): se marcan para distinguirlos de los de Koddo.
                ...subtitleTracks().filter(t => !cat.items.some(item => item.lang === subtitleLang(t.lang || t.name))).map(t => ({ lang: subtitleLang(t.lang || t.name),
                    label: (t.name && t.name !== t.lang ? t.name : trackLabel(t)) + (koddo.list.length ? ' · del servidor' : ''), single: trackLabel(t) + (koddo.list.length ? ' (del servidor)' : ''),
                    selected: !auto.on && !hub.on && !cat.on && hls.subtitleDisplay && hls.subtitleTrack === t.i, choose: () => chooseSubtitle(t.i, true) }))
            ];
            // El español primero (el del servidor o Koddo), luego «Español - StreamHub» y después los demás idiomas.
            const grouped = subtitleGroups(server);
            showMenu(button('subs'), 'Subtítulos', [
                { label: 'Desactivados', selected: !auto.on && !hub.on && !cat.on && (!hls?.subtitleDisplay || hls.subtitleTrack < 0), choose: () => chooseSubtitle(-1, true) },
                ...grouped.filter(item => item.flag === 'es'),
                ...ours,
                ...grouped.filter(item => item.flag !== 'es'),
                ...(hub.on ? [syncMenu()] : [])
            ]);
        };
        button('audio').onclick = () => showMenu(button('audio'), 'Audio', audioTracks().map(t => ({
            label: trackLabel(t),
            selected: hls.audioTrack === t.i, choose: () => { wantedLang = null; hls.audioTrack = t.i; refreshLabels(); }
        })).concat(extraAudio().map(t => ({
            label: language(t.lang) + (t.label ? ' (fuente ' + t.label + ')' : ''), selected: false, choose: () => switchSource(t)
        }))));
        root.addEventListener('pointerdown', event => {
            if (!menu.hidden && !event.target.closest('.own-player__menu, .own-player__pill, .own-player__chip')) menu.hidden = true;
        });

        // «Saltar intro» y «Siguiente episodio», con los tramos que la página ya conoce.
        const skip = button('skip');
        let skipAction;
        const shortcuts = () => {
            let segments = [];
            try { segments = JSON.parse(native.dataset.skipSegments || '[]'); } catch { }
            const t = video.currentTime, d = video.duration;
            const part = segments.find(s => (s.kind === 'intro' || s.kind === 'recap') && t >= s.start && t < s.end - 2);
            skipAction = null;
            if (part) skipAction = { label: part.kind === 'intro' ? 'Saltar intro' : 'Saltar resumen', run: () => { video.currentTime = part.end; } };
            else if (native.dataset.hasNext === 'true' && d > 300) {
                const credits = segments.find(s => s.kind !== 'intro' && s.kind !== 'recap' && s.start > 60)?.start;
                if (t >= (credits ?? d - 60) && t < d - 1) skipAction = { label: 'Siguiente episodio', run: next };
            }
            skip.hidden = !skipAction;
            if (skipAction) skip.textContent = skipAction.label;
        };
        const next = () => {
            report(true);
            if (!playerAction('next')) section?.querySelector('button[aria-label="Siguiente episodio"]')?.click();
        };
        skip.onclick = () => skipAction?.run();
        // Capítulo anterior y siguiente (series); el siguiente marca visto el actual solo si ha llegado a lo que cuenta como visto.
        const episodes = () => {
            button('prev').hidden = (section?.dataset.episodePrevious ?? native.dataset.hasPrevious) !== 'true';
            button('next').hidden = (section?.dataset.episodeNext ?? native.dataset.hasNext) !== 'true';
        };
        episodes();
        const episodesPoll = setInterval(() => { if (closed) clearInterval(episodesPoll); else episodes(); }, 2000);
        button('prev').onclick = () => { report(true); playerAction('previous'); };
        button('next').onclick = next;
        // El servidor (arriba a la derecha): los servidores de la ficha (app del móvil y teles) y «Reportar fallo».
        const chip = root.querySelector('[data-own="chip"]');
        const chipMenu = () => {
            const items = [...document.querySelectorAll('[data-player-server]')].map(server => ({
                label: server.dataset.label || 'Servidor', selected: server.dataset.current === 'true',
                choose: () => { if (server.dataset.current !== 'true') { report(true); server.click(); } }
            }));
            if (document.querySelector('[data-player-report]'))
                items.push({ label: 'Reportar fallo de ' + (chip.textContent.trim() || 'este servidor'), selected: false, choose: () => playerAction('report') });
            if (items.length) showMenu(chip, 'Servidor', items);
        };
        chip.onclick = event => { event.stopPropagation(); chipMenu(); };
        chip.onkeydown = event => { if (event.key === 'Enter' || event.key === ' ') { event.preventDefault(); chipMenu(); } };

        // Estado.
        const paint = () => {
            const d = video.duration, t = video.currentTime;
            const p = Number.isFinite(d) && d > 0 ? t / d : 0;
            root.style.setProperty('--own-progress', (p * 100).toFixed(3) + '%');
            let buffered = 0;
            for (let i = 0; i < video.buffered.length; i++)
                if (video.buffered.start(i) <= t + 1) buffered = Math.max(buffered, video.buffered.end(i));
            root.style.setProperty('--own-buffer', (Number.isFinite(d) && d > 0 ? Math.min(100, buffered / d * 100) : 0).toFixed(2) + '%');
            root.querySelector('[data-own-time]').textContent = clock(t);
            root.querySelector('[data-own-duration]').textContent = clock(d);
            bar.setAttribute('aria-valuemax', String(Math.round(d || 0)));
            bar.setAttribute('aria-valuenow', String(Math.round(t)));
            bar.setAttribute('aria-valuetext', clock(t));
        };
        video.addEventListener('timeupdate', () => { paint(); report(false); shortcuts(); lastSeconds = video.currentTime; });
        video.addEventListener('durationchange', paint);
        video.addEventListener('progress', paint);
        video.addEventListener('waiting', () => root.classList.add('own-player--loading'));
        video.addEventListener('playing', () => {
            root.classList.remove('own-player--loading');
            if (!started) {
                started = true;
                clearTimeout(startTimer);
                // Suena pero no hay imagen (vídeo H.265/HEVC sin las «Extensiones de vídeo HEVC» de Windows): no se queda en
                // solo audio, se vuelve al servidor (plan B) con el motivo.
                setTimeout(() => {
                    if (!closed && !failed && video.videoWidth === 0 && video.currentTime > 0)
                        fail('sin imagen (vídeo H.265: faltan las Extensiones de vídeo HEVC de Windows)');
                }, 8000);
                if (embed && !needsClick(native)) remember(native, 'directo');
                else send({ kind: 'streamhub-own-ok', provider: data.provider, selection: data.selection });
            }
        });
        const syncPlay = () => {
            const paused = video.paused;
            button('play').innerHTML = paused ? icon.play : icon.pause;
            button('play').setAttribute('aria-label', paused ? 'Reproducir' : 'Pausa');
            root.classList.toggle('own-player--paused', paused);
            if (paused) root.classList.add('own-player--awake'); else wake();
            report(true);
        };
        video.addEventListener('play', syncPlay);
        video.addEventListener('pause', syncPlay);
        video.addEventListener('volumechange', () => {
            button('mute').innerHTML = video.muted ? icon.muted : icon.volume;
            button('mute').setAttribute('aria-label', video.muted ? 'Activar sonido' : 'Silenciar');
        });
        video.addEventListener('ended', () => { report(true); if (native.dataset.hasNext === 'true') next(); });
        video.addEventListener('error', () => {
            // El .mp4 original que falla se reintenta por el intermediario (más abajo) antes de dar el reproductor por perdido.
            if (!data.hls && !data.dash && data.original && !started && video.currentSrc !== data.src) return;
            fail('vídeo ' + (video.error?.code ?? ''));
        });
        root.classList.add('own-player--loading');

        // Arranque: si en 12 s no reproduce, vuelve al visor.
        startTimer = setTimeout(() => { if (!started) fail('no arranca'); }, startLimit);
        const start = Math.max(0, Number(data.start) || 0);
        let resumeAt = start;
        if (data.dash && embed && data.original) {
            // Cada petición sale por el marco del servidor (Referer y origen suyos, como Helium); si así no arranca, se
            // prueba una vez directamente (los .mpd de streamplay no piden nada).
            const startDash = (dashjs, relay) => {
                dashRelay = relay ? { frame: native, origin: data.origin } : null;
                const player = dashjs.MediaPlayer().create();
                player.updateSettings({ debug: { logLevel: dashjs.Debug.LOG_LEVEL_NONE }, streaming: { buffer: { fastSwitchEnabled: true } } });
                player.on(dashjs.MediaPlayer.events.ERROR, event => {
                    if (started || closed) return;
                    if (relay) { try { player.reset(); } catch { } startDash(dashjs, false); return; }
                    fail('dash: ' + String(event?.error?.message || event?.error?.code || 'error').slice(0, 120));
                });
                player.initialize(video, data.original + (start > 0 ? '#t=' + Math.floor(start) : ''), true);
                dashPlayer = player;
            };
            loadDash().then(dashjs => { if (!closed) startDash(dashjs, !!data.origin); }, () => fail('dash.js'));
            button('subs').hidden = true;
            button('audio').hidden = true;
        }
        else if (data.hls) {
            // Sin hls.js (iPhone antiguo o sin conexión con su CDN): el HLS del propio navegador, sin menús de pistas.
            const nativeHls = () => {
                if (closed) return;
                if (embed || !video.canPlayType('application/vnd.apple.mpegurl')) { fail('hls.js'); return; }
                video.src = data.src;
                video.addEventListener('loadedmetadata', () => { if (start > 0 && video.duration > start + 10) video.currentTime = start; }, { once: true });
                video.play().catch(() => { video.muted = true; video.play().catch(() => { }); });
            };
            loadLibrary().then(Hls => {
                if (closed) return;
                if (!Hls.isSupported()) { nativeHls(); return; }
                hlsLibrary = Hls;
                startHls(Hls, !!(embed && data.original && data.origin));
            }, nativeHls);
        } else {
            // .mp4 (de un marco o del visor): primero el enlace original, al que el escritorio le pone el Referer (por el
            // intermediario WebView2 lee el archivo entero antes de dar nada); si falla, su intermediario.
            video.src = data.original ? data.original : data.src;
            if (data.original)
                video.addEventListener('error', function retry() {
                    if (started || video.currentSrc === data.src) return;
                    video.removeEventListener('error', retry);
                    video.src = data.src;
                    video.play().catch(() => { });
                }, true);
            video.addEventListener('loadedmetadata', () => { if (start > 0 && video.duration > start + 10) video.currentTime = start; }, { once: true });
            video.play().catch(() => { video.muted = true; video.play().catch(() => { }); });
            button('subs').hidden = true;
            button('audio').hidden = true;
        }
        function startHls(Hls, relay) {
                current.relayed = !!relay;
                const options = { startPosition: resumeAt > 0 ? resumeAt : -1, maxBufferLength: 60, enableWorker: true, renderTextTracksNatively: true };
                if (relay) options.loader = relayLoader(native, data.origin);
                else if (Hls.DefaultConfig?.loader) options.fLoader = textFixLoader(Hls.DefaultConfig.loader);
                hls = new Hls(options);
                hls.on(Hls.Events.MANIFEST_PARSED, () => {
                    // Audio en español si lo hay; subtítulos: lo último elegido, o español si el audio no lo es.
                    const audio = audioTracks();
                    const wanted = wantedLang && audio.find(t => baseLang(t.lang || t.name) === wantedLang);
                    const es = audio.find(spanish);
                    if (wanted) applyWanted();
                    else if (es && audio.length > 1) hls.audioTrack = es.i;
                    if (relay && !learnSources.done) { learnSources.done = true; learnSources(); }
                    video.play().catch(() => { video.muted = true; video.play().catch(() => { }); });
                    refreshLabels();
                });
                const pickSubtitles = () => {
                    const subs = subtitleTracks();
                    if (!subs.length || pickSubtitles.done) return;
                    pickSubtitles.done = true;
                    const saved = localStorage.getItem(subtitleKey);
                    const audio = audioTracks()[hls.audioTrack];
                    let choice = -1;
                    if (saved === 'es-auto') choice = subs.find(spanish)?.i ?? -2;
                    else if (saved && saved !== 'no') choice = subs.find(t => (t.lang || t.name) === saved)?.i ?? -1;
                    else if (!saved && !(audio && spanish(audio))) choice = subs.find(spanish)?.i ?? -2;
                    // En lugar de la traducción automática, los de StreamHub si ya los hay.
                    if (choice === -2 && hub.cues.length) choice = -3;
                    chooseSubtitle(choice);
                    if (!saved) localStorage.removeItem(subtitleKey);
                    maybeHub();
                };
                hls.on(Hls.Events.SUBTITLE_TRACKS_UPDATED, () => { pickSubtitles(); refreshLabels(); });
                hls.on(Hls.Events.AUDIO_TRACKS_UPDATED, () => { applyWanted(); refreshLabels(); });
                hls.on(Hls.Events.AUDIO_TRACK_SWITCHED, refreshLabels);
                hls.on(Hls.Events.SUBTITLE_TRACK_SWITCH, refreshLabels);
                hls.on(Hls.Events.ERROR, (_, error) => {
                    if (!error.fatal) return;
                    // Por el marco no llega: se prueba una vez por el intermediario del escritorio.
                    if (relay && !started) { try { hls.destroy(); } catch { } startHls(Hls, false); return; }
                    // La otra fuente no carga: se vuelve a la anterior en el mismo minuto.
                    if (previousSource && wantedLang) {
                        const back = previousSource;
                        previousSource = null;
                        resumeAt = video.currentTime || resumeAt;
                        wantedLang = back.lang || null;
                        data.original = back.url;
                        try { hls.destroy(); } catch { }
                        startHls(Hls, true);
                        return;
                    }
                    if (error.type === Hls.ErrorTypes.MEDIA_ERROR && recovered++ < 2) { hls.recoverMediaError(); return; }
                    if (error.type === Hls.ErrorTypes.NETWORK_ERROR && started && recovered++ < 3) { hls.startLoad(video.currentTime); return; }
                    fail(error.details || error.type);
                });
                hls.loadSource(relay ? data.original : data.src);
                hls.attachMedia(video);
        }
        paint();
        root.focus({ preventScroll: true });
    }

    // Marcos de servidores: mientras llega el enlace, el marco no se ve (sí se oye nada: aún no reproduce).
    // Subtítulos de StreamHub pedidos desde un reproductor (el propio o «mi reproductor encima»): InlinePlayback los busca
    // (OpenSubtitles, SubDL o traducción local) y los deja en data-embed-subtitles.
    function subtitleHost() { return document.querySelector('[data-subtitle-state]'); }
    // Catálogo de Koddo para cualquier servidor (lo carga StreamHub) y el que está puesto («auto»: su inglés traducido).
    function koddoSubtitles() {
        const select = subtitleHost()?.querySelector('select[data-koddo-subtitle]');
        let list = [];
        try { list = JSON.parse(select?.dataset.koddoSubtitles || '[]'); } catch { }
        return { list: Array.isArray(list) ? list : [], active: select?.dataset.koddoActive || '' };
    }
    function subtitleVersions() {
        const select = subtitleHost()?.querySelector('select[data-remote-subtitle-version]');
        return select ? [...select.options].filter(o => o.value).map(o => ({ value: o.value, label: o.textContent.trim(), selected: o.selected })) : [];
    }
    function subtitleExtras(haveCues) {
        const host = subtitleHost();
        if (!host) return [];
        const state = host.dataset.subtitleState || '';
        // Sin descargas hoy (SubDL 50 y OpenSubtitles 20 al día): se dice, en vez de «no encontrados».
        const quota = state.startsWith('nada') && /descargas/.test(state);
        if (!haveCues) return [{ action: 'add', value: '', label: state === 'buscando' ? 'Buscando subtítulos en español…' :
            quota ? 'Español - StreamHub: sin descargas hasta la 1:00 · reintentar' :
            state.startsWith('nada') ? 'Buscar otra vez subtítulos en español' : 'Añadir subtítulos en español' }];
        return subtitleVersions().filter(v => !v.selected).slice(0, 6).map(v => ({ action: 'version', value: v.value, label: 'Otra versión: ' + v.label }));
    }
    // Botones ocultos de InlinePlayback: capítulo siguiente/anterior y «Reportar fallo».
    function playerAction(name) {
        const target = document.querySelector('[data-player-' + name + ']');
        if (!target) return false;
        target.click();
        return true;
    }
    function requestSubtitles(action, value) {
        if (action === 'next' || action === 'previous' || action === 'report') return playerAction(action);
        const host = subtitleHost();
        if (!host) return false;
        if (action === 'add') { host.querySelector('[data-subtitle-add]')?.click(); return true; }
        if (action === 'streamhub') { host.querySelector('[data-subtitle-providers]')?.click(); return true; }
        if (action === 'koddo') {
            const koddo = host.querySelector('select[data-koddo-subtitle]');
            if (!koddo || ![...koddo.options].some(o => o.value === value)) return false;
            koddo.value = value;
            koddo.dispatchEvent(new Event('change', { bubbles: true }));
            return true;
        }
        const select = host.querySelector('select[data-remote-subtitle-version]');
        if (action !== 'version' || !select || ![...select.options].some(o => o.value === value)) return false;
        select.value = value;
        select.dispatchEvent(new Event('change', { bubbles: true }));
        return true;
    }
    // «Mi reproductor encima» en un marco (o en un marco dentro del marco) pide subtítulos.
    window.addEventListener('message', event => {
        if (event.data?.kind !== 'streamhub-skin-subs') return;
        let source = event.source;
        for (let n = 0; source && n < 6; n++, source = source === source.parent ? null : source.parent)
            if (playerFrames().some(frame => frame.contentWindow === source)) { requestSubtitles(event.data.action, String(event.data.value || '')); return; }
    });
    const playerFrames = () => [...document.querySelectorAll('.inline-playback-screen iframe[data-player-frame], .inline-playback-screen iframe[name="streamhub-koddo"]')]
        .filter(frame => frame.isConnected && /^https:/.test(frame.src));
    function restoreFrame(frame, failed, seconds) {
        clearTimeout(frame._ownPending);
        frame.closest('.inline-playback-screen')?.classList.remove('own-pending');
        if (failed) {
            frame.dataset.ownFallback = frame.src;
            remember(frame, 'falla');
            holdFrame(frame, false);
        }
        frame.style.visibility = '';
        window.streamHubPlaybackProgress?.rearm?.(frame, seconds);
    }
    // Series: al cambiar de episodio se reutiliza el mismo marco con otra dirección. Todo lo que se apuntó del episodio
    // anterior (ya abierto, plan B) se olvida y el reproductor de ese episodio se cierra.
    function frameChanged(frame) {
        if (frame._ownWatched === frame.src) return false;
        if (frame._ownWatched) {
            clearTimeout(frame._ownPending);
            if (current?.frame === frame) current.destroy(false, true);
            delete frame.dataset.ownSrc;
            if (frame.dataset.ownFallback !== frame.src) delete frame.dataset.ownFallback;
        }
        frame._ownWatched = frame.src;
        return true;
    }
    function watchFrame(frame) {
        if (!window.streamHubInlineDesktopPlayer || !frameChanged(frame)) return;
        if (prefersFrame(frame) || needsClick(frame) || frame.dataset.ownFallback) { clearTimeout(frame._ownPending); return; }
        frame.closest('.inline-playback-screen')?.classList.add('own-pending');
        // Sin enlace en 12 s (suele ser un servidor que pide pulsar su «play»): se enseña y se recuerda para la próxima vez.
        // Se sigue escuchando: al pulsar su «play», el vídeo pasa al reproductor de StreamHub.
        frame._ownPending = setTimeout(() => { remember(frame, 'pulsar'); restoreFrame(frame, false); }, pendingLimit);
    }
    new MutationObserver(() => playerFrames().forEach(watchFrame)).observe(document.documentElement,
        { childList: true, subtree: true, attributes: true, attributeFilter: ['src'] });

    function openEmbed(data) {
        const frames = playerFrames();
        const frame = frames.find(f => { try { return new URL(f.src).origin === data.origin; } catch { return false; } })
            ?? (frames.length === 1 ? frames[0] : null);
        if (!frame) return;
        frameChanged(frame);
        if (frame.dataset.ownFallback || frame.dataset.ownSrc === frame.src) return;
        if (data.skip) { restoreFrame(frame, false); return; }
        const section = frame.closest('[data-playback-session]');
        const checkpoint = window.streamHubPlaybackProgress?.checkpoint(section);
        const start = checkpoint && !checkpoint.ended ? checkpoint.seconds : Number(section?.dataset.resumeSeconds) || 0;
        let label = frame.dataset.playerProvider || '';
        try { label = document.querySelector('.player-picker select')?.selectedOptions[0]?.textContent.trim().split(' · ')[0] || new URL(frame.src).hostname; } catch { }
        clearTimeout(frame._ownPending);
        frame.closest('.inline-playback-screen')?.classList.remove('own-pending');
        frame.dataset.ownSrc = frame.src;
        holdFrame(frame, true);
        open({ provider: frame.dataset.playerProvider, selection: 0, src: data.src, original: data.original, origin: data.origin,
            hls: data.hls, dash: data.dash, start, label }, frame, true);
    }

    window.addEventListener('message', event => {
        const data = event.data;
        if (!data || data.kind !== 'streamhub-relay-found' || typeof data.url !== 'string' || typeof data.origin !== 'string') return;
        const frame = playerFrames().find(f => f.contentWindow === event.source);
        if (!frame || frame.dataset.ownFallback || frame.dataset.ownSrc === frame.src) return;
        if (desktopHost) send({ kind: 'streamhub-own-found', url: data.url, origin: data.origin, mp4: data.mp4 === true });
    });

    function receive(data) {
        if (data?.kind === 'streamhub-own-player') {
            const native = document.querySelector('[data-native-player]');
            if (native && native.dataset.playerProvider === data.provider && Number(native.dataset.playerSelection) === data.selection)
                open(data, native, false);
        }
        else if (data?.kind === 'streamhub-own-embed') openEmbed(data);
        else if (data?.kind === 'streamhub-own-close') current?.destroy(false);
        else if (data?.kind === 'streamhub-own-speech-result') current?.speech?.(data);
            else if (data?.kind === 'streamhub-own-speech-fetch') current?.speechFetch?.(data);
    }
    if (desktopHost) window.chrome.webview.addEventListener('message', ({ data }) => receive(data));
    // «Mi reproductor encima» (servidores que no pueden ir aquí): la página del servidor sigue con su vídeo y se le ponen los
    // controles de StreamHub encima. Esta es su configuración: estilo, CSS de este reproductor, título e iconos.
    const ownCss = () => {
        const sheet = [...document.styleSheets].find(s => /\/reproductor-propio(?:\.[a-z0-9]+)?\.css/.test(s.href || ''));
        try { return sheet ? [...sheet.cssRules].map(rule => rule.cssText).join('\n') : ''; } catch { return ''; }
    };
    function skinConfig() {
        const section = document.querySelector('[data-playback-session]');
        const title = (document.querySelector('main h1')?.textContent.trim() || document.querySelector('main img[alt][class*="logo"]')?.alt ||
            document.title || '').split(/\s+[·|–-]\s+StreamHub/i)[0].trim();
        let label = '';
        try { label = document.querySelector('.player-picker select')?.selectedOptions[0]?.textContent.trim().split(' · ')[0] || ''; } catch { }
        return {
            css: ownCss(), style: skinOf(), accent: skinOf() === 'nocturno' ? getComputedStyle(document.documentElement).getPropertyValue('--accent').trim() : '',
            title, episode: section?.dataset.playbackEpisode ? `T${section.dataset.playbackSeason} · E${section.dataset.playbackEpisode}` : '',
            label: label || 'StreamHub', icons: icon, flags: flagSvg,
            episodes: { previous: section?.dataset.episodePrevious === 'true', next: section?.dataset.episodeNext === 'true' },
            report: !!document.querySelector('[data-player-report]'),
            subs: subtitleHost() ? { state: subtitleHost().dataset.subtitleState || '', extras: subtitleExtras(!!document.querySelector('[data-embed-subtitles]') && koddoSubtitles().active === ''),
                koddo: koddoSubtitles(),
                label: (document.querySelector('[data-subtitle-label]')?.getAttribute('data-subtitle-label') || '').replace(/^Subtítulos de /, '') } : null
        };
    }
    const postSkin = frame => { try { frame?.contentWindow?.postMessage({ kind: 'streamhub-skin', cfg: skinConfig() }, '*'); } catch { } };
    // Marcos a la vista sin el reproductor de StreamHub (plan B, «pulsar» o tras un fallo): cada 2 s, por si navegan.
    setInterval(() => {
        if (!window.streamHubInlineDesktopPlayer) return;
        for (const frame of playerFrames()) {
            if (frame.style.visibility === 'hidden' || current?.frame === frame || frame.closest('.own-pending')) continue;
            postSkin(frame);
        }
    }, 2000);

    window.streamHubOwnPlayer = {
        skinConfig, receive,
        // Móvil, Agile TV y tele sin PC: abre el vídeo directo en este reproductor sobre su marca [data-native-player].
        openDirect: (data, native) => { if (native?.isConnected) open(data, native, false); },
        skinAction: data => requestSubtitles(data?.action, String(data?.value || '')),
        active: () => !!current, close: () => current?.destroy(true), lastFailure: () => lastFailure, relayLog: () => relayLog,
        tracks: () => current?.tracks?.() ?? null,
        setSubtitle: value => !!current?.setSubtitle?.(value),
        subtitleOrder: value => !!current?.subtitleOrder?.(value),
        teleCues: () => current?.teleCues?.() ?? null,
        cueText: () => current?.cueText?.() ?? '',
        setAudio: value => !!current?.setAudio?.(value)
    };
})();
