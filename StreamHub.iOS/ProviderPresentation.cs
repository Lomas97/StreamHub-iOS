namespace StreamHub.iOS;

internal static class ProviderPresentation
{
    internal const string Koddo = """
        (() => {
            if (location.origin !== 'https://koddo.to' || !/^\/(?:es\/)?watch-(movie|tv)\/[a-z0-9]{8}\/?$/.test(location.pathname)) return;
            const style = document.createElement('style');
            style.textContent = `
                html:has(.titlePlayer .playerPlayerHost),
                body:has(.titlePlayer .playerPlayerHost) {
                    overflow: hidden !important;
                    scrollbar-width: none !important;
                    background: #000 !important;
                }
                body:has(.titlePlayer .playerPlayerHost) :is(.topbar, footer, [role="navigation"]):not(.playerPlayerHost *) {
                    display: none !important;
                }
                body:has(.titlePlayer .playerPlayerHost) .titlePlayer {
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
