namespace StreamHub.Services;

public static class ProviderPagePresentation
{
    // Only injected in dedicated playback views. Keep controls and captions in their own
    // stacking context. Never stretch a video independently of its player.
    public const string FitViewport = """
        (() => {
            const fit = () => {
                if (!document.head || document.getElementById('streamhub-fit')) return;
                if (!document.querySelector('meta[name="viewport"]')) {
                    const meta = document.createElement('meta');
                    meta.name = 'viewport';
                    meta.content = 'width=device-width, initial-scale=1';
                    document.head.append(meta);
                }
                const style = document.createElement('style');
                style.id = 'streamhub-fit';
                style.textContent = `
                    html:has(body > :is(video,iframe,.jwplayer,.video-js,.plyr):only-of-type),
                    body:has(> :is(video,iframe,.jwplayer,.video-js,.plyr):only-of-type) { margin: 0; }
                    body > :is(video,iframe):only-child,
                    body > :is(.jwplayer,.video-js,.plyr):only-of-type:not(:fullscreen) {
                        box-sizing: border-box !important; position: fixed !important; inset: 0 !important;
                        width: 100% !important; height: 100% !important; max-width: none !important;
                        max-height: none !important; margin: 0 !important; padding: 0 !important;
                        aspect-ratio: auto !important; border: 0; object-fit: contain;
                    }
                    .titlePlayer:has(.playerPlayerHost), .titlePlayer .playerPlayerHost {
                        box-sizing: border-box !important; min-width: 0 !important; min-height: 0 !important;
                        width: 100% !important; height: 100% !important; max-height: none !important;
                        max-width: none !important; padding: 0 !important; aspect-ratio: auto !important;
                    }
                    body :has(.titlePlayer .playerPlayerHost) {
                        transform: none !important; translate: none !important; scale: none !important;
                        filter: none !important; perspective: none !important; contain: none !important;
                        will-change: auto !important; overflow: visible !important; clip-path: none !important;
                        content-visibility: visible !important; container-type: normal !important;
                    }
                    .titlePlayer:has(.playerPlayerHost) {
                        width: 100vw !important; height: 100vh !important; height: 100dvh !important;
                    }
                    .titlePlayer .playerPlayerHost { position: absolute !important; inset: 0 !important; }
                    .titlePlayer .playerPlayerHost video:not(:fullscreen) {
                        width: 100% !important; height: 100% !important; object-fit: contain !important;
                    }
                `;
                if (['vidrock.net','vidnest.fun','meowtv.ru'].includes(location.hostname)) {
                    style.textContent += `
                        html, body { margin: 0 !important; scrollbar-width: none !important; }
                        video:not(:fullscreen) {
                            aspect-ratio: auto !important; object-fit: contain !important;
                            max-height: 100vh !important; max-height: 100dvh !important;
                            max-width: 100vw !important; width: 100% !important; height: 100% !important;
                        }
                    `;
                }
                document.head.append(style);
            };
            if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', fit, {once:true});
            else fit();
        })();
        """;

    internal const string Script = """
        (() => {
            if (window !== window.top) return;
            if (document.getElementById('streamhub-native-page-player')) return;
            let shell;
            let contents;
            let controls = '';
            if (location.origin === 'https://vivarium.st' && /^\/[ms]\/[a-z0-9-]+-\d+$/.test(location.pathname)) {
                shell = '[class*="__frame"]:has(> [class*="__player"] > video), [class*="Watch-module__"][class*="__frame"]';
                contents = ['video'];
                controls = `
                    [data-streamhub-native-shell] > [class*="__player"],
                    [data-streamhub-native-shell] video {
                        width: 100% !important; height: 100% !important; object-fit: contain !important;
                    }
                `;
            } else if (location.origin === 'https://miradetodo.lol' && location.pathname.startsWith('/busqueda/')) {
                // MiraDeTodo añade un sufijo al azar a sus fichas: desde su búsqueda se salta a la que coincide con el título.
                // Si no aparece, la búsqueda se queda a la vista para elegir a mano.
                const wanted = /^#streamhub=(pelicula|serie\.(\d+)\.(\d+))\.([a-z0-9~-]+)$/.exec(location.hash);
                if (!wanted) return;
                const slugs = wanted[4].split('~');
                const kind = wanted[1] === 'pelicula' ? 'pelicula' : 'serie';
                // Muchas fichas llevan un sufijo «-z» y tres letras («the-matrix-zgdg»); otras no («generacion-matrix»).
                const pattern = new RegExp(`^/${kind}/([a-z0-9-]+?)(?:-z[a-z]{3})?/?$`);
                const go = () => {
                    for (const link of document.querySelectorAll(`a[href*="/${kind}/"]`)) {
                        const address = new URL(link.href, location.href);
                        const found = address.origin === location.origin && pattern.exec(address.pathname);
                        if (!found || !slugs.includes(found[1])) continue;
                        const slug = address.pathname.split('/')[2];
                        location.replace(kind === 'pelicula' ? `/pelicula/${slug}/` : `/episodio/${slug}-${wanted[2]}x${wanted[3]}/`);
                        return true;
                    }
                    return false;
                };
                let tries = 0;
                const wait = () => { if (!go() && ++tries < 40) setTimeout(wait, 250); };
                if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', wait, { once: true });
                else wait();
                return;
            } else if (location.origin === 'https://verpeliculasonline.net' && location.pathname.startsWith('/search/')) {
                // VerPeliculasOnline: desde su búsqueda se salta a la ficha cuyo nombre o cartel de TMDb y año coinciden.
                // Si no aparece, se avisa al visor y StreamHub pasa al siguiente servidor.
                const wanted = /^#streamhub=(es|lat|sub)\.(\d{1,4})\.([A-Za-z0-9]{1,64})\.([a-z0-9~-]+)$/.exec(location.hash);
                if (!wanted) return;
                const year = Number(wanted[2]);
                const poster = wanted[3] === '0' ? '' : wanted[3];
                const slugs = wanted[4].split('~');
                const go = () => {
                    // Cloudflare (la verificación la pasa la persona) no tiene la plantilla de la web: se sigue esperando.
                    if (!document.querySelector('#dt_contenedor, #contenedor')) return null;
                    const found = [];
                    for (const item of document.querySelectorAll('.result-item')) {
                        const link = item.querySelector('.title a[href], a[href*="/pelicula/"]');
                        const address = link && new URL(link.href, location.href);
                        const slug = address?.origin === location.origin && /^\/pelicula\/([a-z0-9-]+)\/?$/.exec(address.pathname)?.[1];
                        if (!slug) continue;
                        const shown = Number(item.querySelector('.year')?.textContent.trim());
                        if (year && shown && Math.abs(shown - year) > 1) continue;
                        const image = [...item.querySelectorAll('img')].map(img => img.getAttribute('data-src') || img.getAttribute('src') || '')
                            .some(source => poster && source.split('/').pop().startsWith(poster + '.'));
                        const named = slugs.includes(slug) || slugs.includes(slug.replace(/-\d+$/, ''));
                        if (image || named) found.push({ slug, score: (image ? 2 : 0) + (named ? 1 : 0) + (shown === year ? 1 : 0) });
                    }
                    found.sort((a, b) => b.score - a.score);
                    return found[0]?.slug || '';
                };
                // Con la plantilla de la web ya cargada (no en la verificación de Cloudflare, que la pasa la persona), la
                // búsqueda queda tapada mientras StreamHub salta a la ficha.
                const cover = () => {
                    if (document.getElementById('streamhub-buscando')) return;
                    const style = document.createElement('style');
                    style.id = 'streamhub-buscando';
                    style.textContent = `body > * { visibility: hidden !important; } html, body { background: #000 !important; overflow: hidden !important; }
                        html::after { content: 'Buscando la película…'; position: fixed; inset: 0; display: grid; place-items: center;
                        color: #ddd; font: 600 22px system-ui, sans-serif; background: #000; z-index: 2147483647; }`;
                    document.documentElement.append(style);
                };
                let tries = 0;
                const wait = () => {
                    if (document.querySelector('#dt_contenedor, #contenedor')) cover();
                    const slug = go();
                    if (slug) { location.replace(`/pelicula/${slug}/#streamhub-idioma=${wanted[1]}`); return; }
                    if (slug === '' && document.readyState === 'complete' && ++tries >= 12) { window.__streamHubMissing = true; return; }
                    setTimeout(wait, 250);
                };
                if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', wait, { once: true });
                else wait();
                return;
            } else if (location.origin === 'https://verpeliculasonline.net' && /^\/pelicula\/[a-z0-9-]+\/?$/.test(location.pathname)) {
                // Plantilla DooPlay: StreamHub elige el idioma pedido (la lista de idiomas queda oculta) y solo se ve el vídeo.
                shell = '.dooplay_player';
                contents = ['#playcontainer', '#playeroptions'];
                controls = `
                    /* Su fondo esmerilado (backdrop-filter) encerraba el reproductor fijo dentro de la ficha. */
                    body :has([data-streamhub-native-shell]) { backdrop-filter: none !important; -webkit-backdrop-filter: none !important; }
                    [data-streamhub-native-shell] { display: flex !important; flex-direction: column-reverse; }
                    [data-streamhub-native-shell] #playeroptions { display: none !important; }
                    /* Avisos de publicidad que la página cuelga fuera del reproductor («Online Shop», «Are you 18+?»…). */
                    /* Solo con el reproductor ya localizado: StreamHub lo busca entre lo que está a la vista. */
                    body:has([data-streamhub-native-shell]) > :not([data-streamhub-native-shell]):not(:has([data-streamhub-native-shell])):not(script):not(style),
                    html:has([data-streamhub-native-shell]) > :not(head):not(body) { display: none !important; }
                    [data-streamhub-native-shell] #playeroptions :is(.mCustomScrollBox, .mCSB_container) {
                        height: auto !important; max-height: none !important; overflow: visible !important; margin: 0 !important;
                    }
                    [data-streamhub-native-shell] #playeroptionsul { display: flex !important; flex-wrap: wrap; gap: 6px; margin: 0 !important; }
                    [data-streamhub-native-shell] #playeroptionsul li { flex: 0 0 auto; width: auto !important; margin: 0 !important; }
                    [data-streamhub-native-shell] #playeroptionsul li[data-nume="trailer"] { display: none !important; }
                    [data-streamhub-native-shell] #playcontainer {
                        flex: 1 1 0; min-height: 0; width: 100% !important; height: auto !important; float: none !important;
                        padding: 0 !important; margin: 0 !important; position: relative; z-index: 0;
                    }
                    [data-streamhub-native-shell] :is(#dooplay_player_response, .pframe) {
                        width: 100% !important; height: 100% !important; padding: 0 !important; aspect-ratio: auto !important;
                    }
                    [data-streamhub-native-shell] .pframe iframe {
                        position: absolute !important; inset: 0 !important; width: 100% !important; height: 100% !important;
                    }
                `;
                const language = /^#streamhub-idioma=(es|lat|sub)$/.exec(location.hash)?.[1];
                if (language) {
                    const kinds = { es: /^(?:espa|castell)/, lat: /^latin/, sub: /^(?:sub|vose|ingl)/ };
                    // Netu (hqq.tv, waaw): se prefiere otra opción del mismo idioma; si solo está en Netu, se queda. Su botón de
                    // reproducir lleva una comprobación «no soy un robot» (bot_click) que pulsa la persona, como la de Cloudflare.
                    const netu = /(?:^|[./])(?:hqq|netu|waaw|netuplayer)\b/i;
                    const tried = new Set();
                    let picked = null;
                    let before = '';
                    const frameSource = () => document.querySelector('#dooplay_player_response iframe')?.getAttribute('src') || '';
                    // Su opción «Desconocido» es un cargador (loadermain.appspot.com) que mete Netu en un marco vacío.
                    const netuLoader = () => [...document.querySelectorAll('#dooplay_player_response script[src]')].some(script => {
                        const src = script.getAttribute('src') || '';
                        let code = src;
                        try { if (/^data:text\/javascript;base64,/i.test(src)) code = atob(src.slice(src.indexOf(',') + 1)); } catch { }
                        return /loadermain|hqq\.|netu|waaw/i.test(code);
                    });
                    const choose = () => {
                        // Sus manejadores (jQuery) se enganchan al terminar de cargar: antes, la pulsación no hacía nada.
                        if (document.readyState !== 'complete') return false;
                        // Su «tiempo de anuncio» (10 s antes de cargar el reproductor): sin anuncios no hay nada que esperar.
                        if (window.dtGonza && dtGonza.playeradstime) dtGonza.playeradstime = 0;
                        if (picked && picked.classList.contains('on')) {
                            // Se espera al marco nuevo: el de la opción anterior sigue un momento hasta que llega la respuesta.
                            // Su «tiempo de anuncio» (10 s) deja antes un marco vacío (about:blank): se espera al reproductor.
                            const response = document.querySelector('#dooplay_player_response')?.innerHTML || '';
                            if (!response || response === before) return false;
                            const src = frameSource();
                            const address = /^https?:/i.test(src) ? new URL(src, location.href) : null;
                            return netuLoader() || !!address;
                        }
                        const options = [...document.querySelectorAll('.dooplay_player_option')].filter(option => option.dataset.nume !== 'trailer');
                        if (!options.length) return false;
                        const name = item => (item.querySelector('.title')?.textContent || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').trim().toLowerCase();
                        const option = options.filter(item => kinds[language].test(name(item)) && !tried.has(item))
                            .sort((a, b) => netu.test(a.querySelector('.server')?.textContent || '') - netu.test(b.querySelector('.server')?.textContent || ''))[0];
                        // Esta ficha no tiene ese idioma: StreamHub pasa al siguiente servidor.
                        if (!option) { window.__streamHubMissing = true; return true; }
                        picked = option;
                        before = option.classList.contains('on') ? '' : document.querySelector('#dooplay_player_response')?.innerHTML || '';
                        if (!option.classList.contains('on')) option.click();
                        return false;
                    };
                    let tries = 0;
                    const wait = () => { if (!choose() && ++tries < 160) setTimeout(wait, 250); };
                    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', wait, { once: true });
                    else wait();
                }
            } else if ((location.origin === 'https://__CUEVANA_HOST__' &&
                /^\/(?:pelicula\/[a-z0-9-]+|serie\/[a-z0-9-]+\/episodio-\d+x\d+)\/?$/.test(location.pathname)) ||
                (location.origin === 'https://miradetodo.lol' &&
                /^\/(?:pelicula\/[a-z0-9-]+|episodio\/[a-z0-9-]+-\d+x\d+)\/?$/.test(location.pathname))) {
                // Cuevana y MiraDeTodo usan la misma plantilla: pestañas de idioma con sus opciones y el marco del vídeo.
                shell = '#player';
                contents = ['.tabs-video [data-server]', '.video'];
                controls = `
                    [data-streamhub-native-shell] { display: flex !important; flex-direction: column; }
                    [data-streamhub-native-shell] .tabs-video { flex: 0 0 auto; position: relative; z-index: 3; }
                    /* Sus menús de idioma y proveedor caen encima del vídeo: el vídeo queda en una capa inferior. */
                    [data-streamhub-native-shell] .video { flex: 1 1 0; min-height: 0; padding: 0 !important; position: relative; z-index: 0; }
                    [data-streamhub-native-shell] .video-sandbox,
                    [data-streamhub-native-shell] .video-sandbox iframe {
                        width: 100% !important; height: 100% !important; padding: 0 !important;
                        aspect-ratio: auto !important; box-sizing: border-box;
                    }
                `;
            } else if (location.origin === 'https://sololatino.net' &&
                /^\/(?:pelicula\/[a-z0-9-]+|serie\/[a-z0-9-]+\/temporada-\d+\/episodio-[1-9]\d*)$/.test(location.pathname)) {
                // Solo el bloque del reproductor: pestañas de idioma, botones de servidor y el marco.
                // El resto de la página (anuncios) no puede abrir ventanas ni sacar al visor de la ficha.
                try { Object.defineProperty(window, 'open', { value: () => null, configurable: false, writable: false }); } catch { }
                document.addEventListener('click', event => {
                    const link = event.target.closest?.('a[href]');
                    if (link && !link.closest('[data-streamhub-native-shell]') && !link.getAttribute('href').startsWith('#'))
                        event.preventDefault();
                }, true);
                shell = '#player-section';
                contents = ['#main-player-wrap iframe'];
                controls = `
                    [data-streamhub-native-shell] { display: flex !important; flex-direction: column; }
                    [data-streamhub-native-shell] > :is(.flex, [data-lang-group]) { flex: 0 0 auto; margin: 0 !important; padding: 2px 6px; }
                    [data-streamhub-native-shell] #btn-expand-player { display: none !important; }
                    [data-streamhub-native-shell] .player-wrap, [data-streamhub-native-shell] #player-frame {
                        flex: 1 1 0; min-height: 0; width: 100% !important; height: 100% !important;
                        aspect-ratio: auto !important; padding: 0 !important; margin: 0 !important;
                    }
                    [data-streamhub-native-shell] iframe { width: 100% !important; height: 100% !important; }
                `;
            } else if (location.origin === 'https://flystream.net' && /^\/(?:movie|tv)\/[1-9]\d*$/.test(location.pathname)) {
                // FlyStream mounts the phone controls outside .player-slot before creating the video.
                shell = '.player-slot .reel-player-mount, .rp.rp--theater';
                contents = ['video.rp__video, .rp__upnext-play'];
                controls = `
                    [data-streamhub-native-shell] .rp {
                        position: absolute !important; inset: 0 !important;
                        width: 100% !important; height: 100% !important; max-height: none !important;
                    }
                `;
            } else if (location.origin === 'https://arrowtv.st' && /^\/watch\/(?:movie|tv)\/\d+$/.test(location.pathname)) {
                shell = '.watch-layout';
                contents = ['.watch-desktop-topbar', 'iframe'];
                controls = `
                    [data-streamhub-native-shell] { display: flex !important; flex-direction: column; }
                    [data-streamhub-native-shell] :is(.watch-mobile-header,.cz-watch-label,.cz-watch-hint) { display: none !important; }
                    [data-streamhub-native-shell] .watch-mobile-server { padding: 2px !important; margin: 0 !important; }
                    [data-streamhub-native-shell] .watch-desktop-topbar { flex: 0 0 auto; }
                    [data-streamhub-native-shell] > :is(iframe, :has(iframe)) { flex: 1 1 0; min-height: 0; }
                    [data-streamhub-native-shell] iframe {
                        width: 100% !important; height: 100% !important; margin: 0 !important;
                        min-height: 0 !important; flex: 1 1 0 !important; box-sizing: border-box !important; border: 0 !important;
                    }
                `;
            } else if (location.origin === 'https://reelix.ac' && /^\/watch\/(?:movie|tv)\/\d+$/.test(location.pathname)) {
                shell = '.reel-player-column';
                contents = ['.reel-player-toolbar', '.reel-player-shell'];
                controls = `
                    [data-streamhub-native-shell] { display: flex !important; flex-direction: column; }
                    [data-streamhub-native-shell] :is(.reel-player-note,.reel-player-direct-note) { display: none !important; }
                    [data-streamhub-native-shell] .reel-player-toolbar { flex: 0 0 auto; }
                    [data-streamhub-native-shell] .reel-player-shell { flex: 1 1 0; min-height: 0; }
                    [data-streamhub-native-shell] .reel-player-frame {
                        height: 100% !important; min-height: 0 !important; aspect-ratio: auto !important;
                        box-sizing: border-box !important; padding: 0 !important;
                    }
                `;
            } else if (location.origin === 'https://jkanime.net' && /^\/[a-z0-9][a-z0-9-]*\/[1-9]\d*\/$/.test(location.pathname)) {
                // Solo el reproductor del episodio; el servidor elegido en StreamHub llega como ?servidor=N.
                shell = '#video_box';
                contents = ['iframe'];
                controls = `
                    [data-streamhub-native-shell] iframe {
                        width: 100% !important; height: 100% !important; aspect-ratio: auto !important;
                    }
                `;
                const server = new URLSearchParams(location.search).get('servidor');
                if (server && /^\d{1,2}$/.test(server)) {
                    const choose = () => {
                        const button = document.querySelector(`a.servers[href="#option${server}"]`);
                        if (!button) return false;
                        button.click();
                        return true;
                    };
                    const wait = () => { if (!choose()) setTimeout(wait, 300); };
                    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', wait, { once: true });
                    else wait();
                }
            } else return;
            const install = () => {
                const style = document.createElement('style');
                style.id = 'streamhub-native-page-player';
                style.textContent = `
                    html:has([data-streamhub-native-shell]), body:has([data-streamhub-native-shell]) {
                        background: #000 !important;
                        overflow: hidden !important;
                        scrollbar-width: none !important;
                        margin: 0 !important;
                    }
                    body:has([data-streamhub-native-shell]) { visibility: hidden !important; }
                    body :has([data-streamhub-native-shell]) {
                        transform: none !important; filter: none !important; perspective: none !important;
                        contain: none !important; will-change: auto !important; overflow: visible !important;
                        clip-path: none !important; content-visibility: visible !important;
                    }
                    [data-streamhub-native-shell] {
                        box-sizing: border-box !important; padding: 0 !important;
                        min-height: 0 !important; min-width: 0 !important; aspect-ratio: auto !important;
                        visibility: visible !important;
                        position: fixed !important;
                        inset: 0 !important;
                        width: 100% !important;
                        height: 100% !important;
                        max-width: none !important;
                        max-height: none !important;
                        margin: 0 !important;
                        border-radius: 0 !important;
                        background: #000;
                        z-index: 2147483647;
                    }
                    [data-streamhub-native-shell] iframe {
                        display: block; border: 0; max-height: 100%; max-width: 100%;
                    }
                    [data-streamhub-native-shell] .reel-player-shell iframe {
                        width: 100% !important; height: 100% !important;
                    }
                    ${controls}
                `;
                document.head.append(style);
                let active;
                const update = () => {
                    const player = Array.from(document.querySelectorAll(shell))
                        .filter(node => node.getClientRects().length && !node.closest('[hidden]'))
                        .find(node => (location.hostname === 'flystream.net' && node.matches('.rp.rp--theater') ||
                            contents.every(selector => node.querySelector(selector))) &&
                            (location.hostname !== 'flystream.net' || node.getClientRects().length > 0));
                    const target = player || (location.origin === 'https://vivarium.st' &&
                        Array.from(document.querySelectorAll('video:not([data-preview])'))
                            .filter(v => v.getClientRects().length && !v.closest('aside, header, footer, [role="banner"]') && !v.loop)
                            .sort((a,b) => b.clientWidth - a.clientWidth)[0]
                            ?.parentElement?.closest('[class*="__player"], [data-player], [class*="__frame"], [class*="player" i]'));
                    if ((target || undefined) === active) return;
                    active?.removeAttribute('data-streamhub-native-shell');
                    active = target || undefined;
                    active?.setAttribute('data-streamhub-native-shell', '');
                };
                let scheduled = false;
                const schedule = () => {
                    if (scheduled) return;
                    scheduled = true;
                    requestAnimationFrame(() => { scheduled = false; update(); });
                };
                window.addEventListener('resize', schedule);
                window.visualViewport?.addEventListener('resize', schedule);
                new MutationObserver(schedule).observe(document.body, {
                    childList: true, subtree: true, attributes: true, attributeFilter: ['class', 'hidden']
                });
                update();
                if (location.origin === 'https://vivarium.st') {
                    document.addEventListener('click', event => {
                        const button = event.target.closest?.('button,[role="button"]');
                        if (!event.isTrusted || !button?.closest('[data-streamhub-native-shell]') ||
                            ![button.getAttribute('aria-label'), button.title].some(label =>
                                /^(?:(?:exit|salir de) )?(?:full[\s-]*screen|pantalla completa)$/i.test(label?.trim() || '')))
                            return;
                        if (!document.fullscreenElement)
                            document.documentElement.toggleAttribute('data-streamhub-player-fullscreen');
                    }, true);
                    document.addEventListener('fullscreenchange', () =>
                        document.documentElement.removeAttribute('data-streamhub-player-fullscreen'));
                }
            };
            if (document.body) install();
            else document.addEventListener('DOMContentLoaded', install, { once: true });
        })()
        """;

    public static string? For(Uri address) =>
        address is { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 } &&
        (ProviderDomains.Canonical(address.IdnHost) is "flystream.net" or "vivarium.st" or "arrowtv.st" or "reelix.ac" or "jkanime.net" or NativePageAddresses.SoloLatinoHost or NativePageAddresses.MiraDeTodoHost or NativePageAddresses.VerPeliculasHost ||
         NativePageAddresses.IsCuevana(address)) ? Script.Replace("__CUEVANA_HOST__", address.IdnHost, StringComparison.Ordinal) : null;
}
