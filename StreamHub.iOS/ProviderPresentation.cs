namespace StreamHub.iOS;

internal static class ProviderPresentation
{
    internal const string Koddo = """
        (() => {
            if (location.origin !== 'https://koddo.to' || !/^\/(?:es\/)?watch-(movie|tv)\/[a-z0-9]{8}\/?$/.test(location.pathname)) return;
            const style = document.createElement('style');
            document.addEventListener('playing', ({ target }) => {
                if (target instanceof HTMLVideoElement && target.closest('.titlePlayer .playerPlayerHost'))
                    document.documentElement.classList.add('streamhub-koddo-playing');
            }, true);
            style.textContent = `
                html.streamhub-koddo-playing,
                html.streamhub-koddo-playing body {
                    overflow: hidden !important;
                    scrollbar-width: none !important;
                    background: #000 !important;
                }
                html.streamhub-koddo-playing :is(.topbar, footer, [role="navigation"]):not(.playerPlayerHost *) {
                    display: none !important;
                }
                html.streamhub-koddo-playing .titlePlayer {
                    position: fixed !important;
                    inset: 0 !important;
                    width: 100% !important;
                    height: 100% !important;
                    max-width: none !important;
                    max-height: none !important;
                    margin: 0 !important;
                    border-radius: 0 !important;
                    background: #000 !important;
                    z-index: 10000 !important;
                }
                .titlePlayer .playerPlayerHost video { object-fit: contain; }
            `;
            document.head?.append(style);
        })();
        """;
}
