namespace StreamHub.Services;

public static class ProviderPagePresentation
{
    internal const string Script = """
        (() => {
            if (window !== window.top) return;
            if (document.getElementById('streamhub-native-page-player')) return;
            let shell;
            let contents;
            let controls = '';
            if (location.origin === 'https://vivarium.st' && /^\/[ms]\/[a-z0-9-]+-\d+$/.test(location.pathname)) {
                shell = '[class*="Watch-module__"][class*="__frame"]';
                contents = ['video'];
                controls = `
                    [data-streamhub-native-shell] video {
                        width: 100% !important; height: 100% !important; object-fit: contain !important;
                    }
                `;
            } else if (location.origin === 'https://cuevana3n.pro' &&
                /^\/(?:pelicula\/[a-z0-9-]+|serie\/[a-z0-9-]+\/episodio-\d+x\d+)\/?$/.test(location.pathname)) {
                shell = '#player';
                contents = ['.tabs-video [data-server]', '.video'];
                controls = `
                    [data-streamhub-native-shell] { display: flex !important; flex-direction: column; }
                    [data-streamhub-native-shell] .tabs-video { flex: 0 0 auto; position: relative; z-index: 1; }
                    [data-streamhub-native-shell] .video { flex: 1 1 0; min-height: 0; padding: 0 !important; }
                    [data-streamhub-native-shell] .video-sandbox iframe { width: 100%; height: 100%; }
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
                    [data-streamhub-native-shell] { margin: 0 !important; }
                    [data-streamhub-native-shell] iframe { width: 100%; }
                `;
            } else if (location.origin === 'https://reelix.ac' && /^\/watch\/(?:movie|tv)\/\d+$/.test(location.pathname)) {
                shell = '.reel-player-column';
                contents = ['.reel-player-toolbar', '.reel-player-shell'];
                controls = `
                    [data-streamhub-native-shell] { display: flex !important; flex-direction: column; }
                    [data-streamhub-native-shell] .reel-player-toolbar { flex: 0 0 auto; }
                    [data-streamhub-native-shell] .reel-player-shell { flex: 1 1 0; min-height: 0; }
                `;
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
                    ${controls}
                `;
                document.head.append(style);
                let active;
                const update = () => {
                    const player = Array.from(document.querySelectorAll(shell))
                        .find(node => (location.hostname === 'flystream.net' && node.matches('.rp.rp--theater') ||
                            contents.every(selector => node.querySelector(selector))) &&
                            (location.hostname !== 'flystream.net' || node.getClientRects().length > 0));
                    const target = player || (location.origin === 'https://vivarium.st' &&
                        Array.from(document.querySelectorAll('video:not([data-preview])'))
                            .filter(v => !v.closest('aside, header, footer, [role="banner"]') && !v.loop)
                            .sort((a,b) => b.clientWidth - a.clientWidth)[0]
                            ?.closest('[class*="__player"], [class*="player" i], [data-player], [class*="__frame"]'));
                    if ((target || undefined) === active) return;
                    active?.removeAttribute('data-streamhub-native-shell');
                    active = target || undefined;
                    active?.setAttribute('data-streamhub-native-shell', '');
                };
                new MutationObserver(update).observe(document.body, {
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
        address.IdnHost is "flystream.net" or "vivarium.st" or NativePageAddresses.CuevanaHost or "arrowtv.st" or "reelix.ac" ? Script : null;
}
