namespace StreamHub.Services;

/// <summary>
/// Arranque automático del vídeo de los reproductores de los servidores: lo usan el escritorio y Big Picture (en cada marco), y
/// los visores de iPhone (en cada marco) y Android (en la página). Insiste hasta que el vídeo reproduce de verdad (como mucho
/// 15 minutos): mientras hay una verificación en pantalla no toca nada (la hace la persona, en el PC, la tele o el móvil) y,
/// cuando desaparece, vuelve a pulsar el recuadro de inicio o el play. Nunca pulsa nada con aspecto de verificación.
/// </summary>
public static class PlayerAutoPlay
{
    public const string Script = """
        (() => {
            if (window.streamHubAutoPlay) return;
            window.streamHubAutoPlay = true;
            const verification = /robot|captcha|verif|human|turnstile/i;
            const buttons = [
                '.jw-display-icon-container .jw-icon', '.jw-icon-display', '.vjs-big-play-button', '.plyr__control--overlaid',
                'button[aria-label="Play"]', 'button[aria-label="Reproducir"]', '.play-button', '.btn-play', '.ytp-large-play-button', '#bigplay'
            ];
            const loaders = ['.play-box', '#play-box', '.vplayer-start', '.player-start', '#bigPlay', '.jw-bigplay', '#playbtnx', '.playbtnx'];
            // Capas de anuncio a pantalla completa por encima del reproductor: marcos sin dirección («virus encontrados»)
            // o cortinas casi transparentes con un enlace que abren publicidad al primer clic.
            const adLayer = element => {
                const style = getComputedStyle(element);
                if (style.position !== 'fixed' || +style.zIndex < 2147483000) return false;
                const box = element.getBoundingClientRect();
                if (box.width * box.height < innerWidth * innerHeight * 0.5) return false;
                if (element.tagName === 'IFRAME') return !element.getAttribute('src') || element.src.startsWith('about:');
                return !element.querySelector('video, iframe[src], canvas') && +style.opacity < 0.2 && !!element.querySelector('a[href]');
            };
            const clean = () => {
                for (const element of document.querySelectorAll('body > div, body > iframe, body > a'))
                    if (adLayer(element)) element.remove();
            };
            let pending = false;
            new MutationObserver(() => {
                if (pending) return;
                pending = true;
                setTimeout(() => { pending = false; clean(); }, 150);
            }).observe(document, { childList: true, subtree: true });
            document.addEventListener('DOMContentLoaded', clean);
            const blocked = element => !!element.closest('[id],[class]') && [...(function* () {
                for (let node = element; node && node.nodeType === 1; node = node.parentElement)
                    yield (node.id || '') + ' ' + (typeof node.className === 'string' ? node.className : '');
            })()].some(text => verification.test(text));
            const visible = element => {
                const box = element.getBoundingClientRect(), style = getComputedStyle(element);
                return box.width > 30 && box.height > 30 && style.visibility !== 'hidden' && style.display !== 'none' && +style.opacity > 0;
            };
            // Una verificación a la vista en este documento: reCAPTCHA, hCaptcha, Turnstile o el desafío de Cloudflare.
            const verifying = () => [...document.querySelectorAll('iframe[src*="recaptcha"], iframe[src*="hcaptcha.com"], ' +
                'iframe[src*="challenges.cloudflare.com"], .g-recaptcha, .h-captcha, .cf-turnstile, #challenge-form')]
                // El distintivo de reCAPTCHA invisible (v3) no pide nada a la persona.
                .filter(element => !element.closest('.grecaptcha-badge') && !/size=invisible/.test(element.src || '')).some(visible);
            // Hecha por la persona: el widget deja su respuesta en el formulario (el recuadro sigue a la vista, ya marcado).
            const solved = () => [...document.querySelectorAll('textarea[name="g-recaptcha-response"], ' +
                'textarea[name="h-captcha-response"], input[name="cf-turnstile-response"]')].some(field => (field.value || '').length > 20);
            // Tras hacerla: el botón «Continuar» del formulario de la verificación, una vez (lo que pulsaría la persona).
            let submittedAt = 0;
            const proceed = () => {
                if (Date.now() - submittedAt < 10000) return;
                const widget = document.querySelector('.g-recaptcha, .h-captcha, .cf-turnstile, iframe[src*="recaptcha"], ' +
                    'iframe[src*="hcaptcha.com"], iframe[src*="challenges.cloudflare.com"]');
                const form = widget && widget.closest('form');
                if (!form) return;
                submittedAt = Date.now();
                const button = [...form.querySelectorAll('button[type="submit"], input[type="submit"], button:not([type])')].find(visible);
                if (button) button.click();
                else if (form.requestSubmit) form.requestSubmit();
            };
            const main = () => [...document.querySelectorAll('video')]
                .map(video => ({ video, area: video.clientWidth * video.clientHeight }))
                .filter(item => item.area >= innerWidth * innerHeight * 0.3)
                .sort((a, b) => b.area - a.area)[0]?.video;
            // Uqload: los primeros 15 s son un anuncio de la propia página; si empieza desde el principio, se saltan una vez.
            if (/(^|\.)uqload\./i.test(location.hostname)) {
                const skip = () => {
                    const video = main();
                    if (!video || video.dataset.streamHubSkipped) return;
                    if (!video.paused && Number.isFinite(video.duration) && video.duration > 120 && video.currentTime > 0.3) {
                        video.dataset.streamHubSkipped = '1';
                        if (video.currentTime < 15) video.currentTime = 15;
                    }
                };
                setInterval(skip, 500);
            }
            let started = 0, tick = 0, triedPlay = false, playing = 0, lastTime = -1, timer = 0;
            const step = () => {
                if (Date.now() - started > 15 * 60000) { clearInterval(timer); timer = 0; return; }
                tick++;
                // Mientras se verifica, esperar: al terminar se vuelve a empezar (recuadro de inicio o play enseguida).
                if (verifying()) {
                    if (!solved()) { tick = 0; triedPlay = false; return; }
                    proceed();
                }
                const video = main();
                if (!video) {
                    // Reproductores que solo crean el vídeo al pulsar su recuadro de inicio (Powvideo, Streamplay…): cada 6 s.
                    if (tick % 4 === 1) {
                        const loader = [...document.querySelectorAll(loaders.join(','))].find(item => !blocked(item) && visible(item));
                        if (loader) loader.click();
                    }
                    return;
                }
                // Reproduce de verdad: sin pausa y el tiempo avanza en dos comprobaciones seguidas. Entonces se deja en paz
                // (una pausa de la persona no se toca).
                if (!video.paused && video.currentTime > lastTime + 0.2) {
                    lastTime = video.currentTime;
                    if (++playing >= 2) { clearInterval(timer); timer = 0; }
                    return;
                }
                playing = 0;
                lastTime = video.currentTime;
                if (!video.paused) return;
                // Primero play(); el botón del reproductor solo si ese intento no arrancó (en Vidrock y otros el botón
                // alterna: pulsarlo justo después de play() volvía a pausar el vídeo).
                if (!triedPlay) {
                    triedPlay = true;
                    const start = video.play();
                    if (start && start.catch) start.catch(() => {});
                    return;
                }
                triedPlay = false;
                for (const selector of buttons) {
                    const button = document.querySelector(selector);
                    if (button && !blocked(button) && visible(button)) { button.click(); break; }
                }
            };
            const run = () => {
                started = Date.now(); tick = 0; triedPlay = false; playing = 0; lastTime = -1;
                if (!timer) timer = setInterval(step, 1500);
            };
            run();
            // El escritorio lo vuelve a lanzar cuando desaparece una verificación (hecha en el PC, la tele o el móvil).
            Object.defineProperty(window, '__streamHubAutoPlayAgain', { value: run });
        })()
        """;
}
