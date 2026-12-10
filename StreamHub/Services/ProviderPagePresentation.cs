namespace StreamHub.Services;

public static class ProviderPagePresentation
{
    internal const string Script = """
        (() => {
            if (window !== window.top) return;
            let shell;
            let contents;
            let controls = '';
            if (location.origin === 'https://vivarium.st' && /^\/[ms]\/[a-z0-9-]+-\d+$/.test(location.pathname)) {
                shell = '[class*="Watch-module__"][class*="__frame"]';
                contents = ['[class*="VideoPlayer-module__"][class*="__player"] video'];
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
            } else return;
            const install = () => {
                const style = document.createElement('style');
                style.id = 'streamhub-native-page-player';
                style.textContent = `
                    html, body {
                        background: #000 !important;
                        overflow: hidden !important;
                        scrollbar-width: none !important;
                        margin: 0 !important;
                    }
                    body { visibility: hidden !important; }
                    [data-streamhub-native-shell] {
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
                        .find(node => contents.every(selector => node.querySelector(selector)));
                    if (player === active) return;
                    active?.removeAttribute('data-streamhub-native-shell');
                    active = player;
                    active?.setAttribute('data-streamhub-native-shell', '');
                };
                new MutationObserver(update).observe(document.body, { childList: true, subtree: true });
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
        address.IdnHost is "vivarium.st" or NativePageAddresses.CuevanaHost ? Script : null;
}
