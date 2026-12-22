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
            } else if (location.origin === 'https://cinehaxplus.com' &&
                /^\/(?:pelicula\/[a-z0-9-]+-\d{4}|serie\/[a-z0-9-]+\/temporada\/\d+\/episodio\/[1-9]\d*)$/.test(location.pathname)) {
                // Su reproductor propio (menú de idioma dentro) y, debajo, sus menús de audio y servidor. Arranca solo.
                shell = '#watch .player[data-player]';
                contents = ['.facade'];
                controls = `
                    [data-streamhub-native-shell] { display: flex !important; flex-direction: column; }
                    [data-streamhub-native-shell] > .facade {
                        flex: 1 1 0; min-height: 0; width: 100% !important; height: auto !important;
                        aspect-ratio: auto !important; margin: 0 !important; border-radius: 0 !important;
                    }
                    [data-streamhub-native-shell] > .pl-bar { flex: 0 0 auto; margin: 0 !important; }
                    [data-streamhub-native-shell] :is(.mp, .cfp-player, .cfp-screen, .cfp-frame, .plyr, .facade-poster, .facade-poster img) {
                        width: 100% !important; height: 100% !important; max-height: none !important; aspect-ratio: auto !important;
                    }
                    [data-streamhub-native-shell] .plyr__video-wrapper { height: 100% !important; aspect-ratio: auto !important; }
                    [data-streamhub-native-shell] video { object-fit: contain !important; }
                    .mm-ad-below-player { display: none !important; }
                `;
                // Su reproductor lee la lista de anuncios (antes y a mitad de la película) de #mp-config:
                // se vacía antes de que arranque, como haría un bloqueador de anuncios.
                const noAds = () => {
                    const config = document.getElementById('mp-config');
                    if (!config || config.dataset.streamhubNoAds) return;
                    try {
                        const value = JSON.parse(config.textContent);
                        value.ads = [];
                        value.adCount = 0;
                        delete value.house;
                        delete value.mid;
                        config.textContent = JSON.stringify(value);
                        config.dataset.streamhubNoAds = '1';
                    } catch { }
                };
                document.addEventListener('readystatechange', noAds);
                new MutationObserver(noAds).observe(document, { childList: true, subtree: true });
                let tries = 0;
                const start = () => {
                    const facade = document.querySelector('#watch .player[data-player] > .facade');
                    if (facade?.classList.contains('is-playing')) return;
                    const play = facade?.querySelector(':scope > .facade-play');
                    if (play) { play.click(); return; }
                    if (++tries < 40) setTimeout(start, 250);
                };
                if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start, { once: true });
                else start();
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
        (ProviderDomains.Canonical(address.IdnHost) is "flystream.net" or "vivarium.st" or "arrowtv.st" or "reelix.ac" or "jkanime.net" or NativePageAddresses.SoloLatinoHost or NativePageAddresses.MiraDeTodoHost or NativePageAddresses.CineHaxHost ||
         NativePageAddresses.IsCuevana(address)) ? Script.Replace("__CUEVANA_HOST__", address.IdnHost, StringComparison.Ordinal) : null;
}
