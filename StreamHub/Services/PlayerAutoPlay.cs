namespace StreamHub.Services;

/// <summary>
/// Arranque automático del vídeo de los reproductores de los servidores: lo usan el escritorio y Big Picture (en cada marco), y
/// los visores de iPhone (en cada marco) y Android (en la página). Insiste hasta que el vídeo reproduce de verdad (como mucho
/// 15 minutos): mientras hay una verificación en pantalla no toca nada (la hace la persona, en el PC, la tele o el móvil) y,
/// cuando desaparece, vuelve a pulsar el recuadro de inicio o el play. Nunca pulsa nada con aspecto de verificación.
/// Una vez que el vídeo ha reproducido, una pausa (tuya o del mando) lo deja parado: no se vuelve a dar al play.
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
            // Powvideo y Streamplay: sus reproductores necesitan un clic en el vídeo o en el reproductor para arrancar
            // (Powvideo el centro; Streamplay la zona izquierda y espere ~2500 ms), como en el auditor de proveedores.
            const host = (location.hostname || '').toLowerCase();
            const powvideo = /powvideo|powwideo/.test(host);
            const streamplay = /streamplay|straemplay/.test(host);
            const playWait = streamplay ? 2500 : powvideo ? 1800 : 1200;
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
            // Reto desplegado (imágenes/audio): no se da por hecho aunque ya haya un token; hay que esperar a que desaparezca.
            const challenging = () => [...document.querySelectorAll('iframe[src*="recaptcha"][src*="bframe"], ' +
                'iframe[src*="challenges.cloudflare.com"], iframe[src*="hcaptcha.com"]')]
                .filter(element => !/size=invisible/.test(element.src || ''))
                .some(element => {
                    if (!visible(element)) return false;
                    const box = element.getBoundingClientRect();
                    const src = element.src || '';
                    if (/recaptcha/.test(src)) return box.width >= 150 && box.height >= 100;
                    if (/challenges\.cloudflare\.com/.test(src)) return box.height > 140;
                    return box.height > 160;
                });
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
            const jwIdle = () => !!document.querySelector('.jw-state-idle');
            const playerElement = videoFirst => {
                const selector = videoFirst
                    ? 'video, #vplayer, .jwplayer, .video-js, [class*="player"]'
                    : '#vplayer, .jwplayer, .video-js, video, [class*="player"]';
                for (const element of document.querySelectorAll(selector)) {
                    if (!visible(element)) continue;
                    const box = element.getBoundingClientRect();
                    if (box.width >= 40 && box.height >= 40) return element;
                }
                return null;
            };
            // Clic real por coordenadas (dispara los mismos eventos que el ratón sobre el reproductor).
            const clickAt = (element, fx, fy) => {
                if (!element) return false;
                const box = element.getBoundingClientRect();
                if (box.width < 20 || box.height < 20) return false;
                const x = box.left + box.width * fx, y = box.top + box.height * fy;
                const target = document.elementFromPoint(x, y) || element;
                const fire = (type, pointer) => {
                    let event;
                    if (pointer && typeof PointerEvent === 'function')
                        event = new PointerEvent(type, { bubbles: true, cancelable: true, view: window, clientX: x, clientY: y, button: 0, pointerType: 'mouse', isPrimary: true });
                    else
                        event = new MouseEvent(type, { bubbles: true, cancelable: true, view: window, clientX: x, clientY: y, button: 0 });
                    target.dispatchEvent(event);
                };
                fire('pointerdown', true); fire('mousedown', false); fire('pointerup', true); fire('mouseup', false); fire('click', false);
                return true;
            };
            const clickCenter = () => clickAt(playerElement(false), 0.5, 0.5);
            const clickLeftZone = () => clickAt(playerElement(true), 0.25, 0.5);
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
            let waitUntil = 0, lastZoneAt = 0, lastCenterAt = 0, lastOverlayAt = 0;
            const step = () => {
                if (Date.now() - started > 15 * 60000) { clearInterval(timer); timer = 0; return; }
                tick++;
                // Mientras se verifica, esperar: al terminar se vuelve a empezar (recuadro de inicio o play enseguida).
                // Un reto de imágenes/audio no se da por terminado hasta que hay token y el reto ya no está a la vista.
                if (verifying()) {
                    if (!solved() || challenging()) { tick = 0; triedPlay = false; return; }
                    proceed();
                }
                if (Date.now() < waitUntil) return;
                const video = main();
                // Streamtape: una capa transparente («.play-overlay») tapa el reproductor y el vídeo no recibe su dirección
                // hasta pulsarla con el ratón; se pulsa por coordenadas, como haría la persona.
                const overlay = [...document.querySelectorAll('.play-overlay')].find(item => !blocked(item) && visible(item));
                if (overlay && Date.now() - lastOverlayAt > 3000) {
                    lastOverlayAt = Date.now();
                    clickAt(overlay, 0.5, 0.5);
                    waitUntil = Date.now() + playWait;
                    return;
                }
                if (!video) {
                    if (streamplay && Date.now() - lastZoneAt > 4000) {
                        lastZoneAt = Date.now();
                        clickLeftZone();
                    }
                    // Reproductores que solo crean el vídeo al pulsar su recuadro de inicio (Powvideo, Streamplay…): cada 6 s.
                    if (tick % 4 === 1) {
                        const loader = [...document.querySelectorAll(loaders.join(','))].find(item => !blocked(item) && visible(item));
                        if (loader) { loader.click(); waitUntil = Date.now() + playWait; return; }
                    }
                    if (powvideo && Date.now() - lastCenterAt > 2500) {
                        lastCenterAt = Date.now();
                        if (clickCenter()) { waitUntil = Date.now() + 1800; return; }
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
                // JW Player parado (Powvideo, Voe): play() sobre su <video> lo deja «sin pausa» pero vacío (readyState 0) y
                // JW sigue en «idle»; antes eso contaba como reproduciendo y no se volvía a intentar. Se le pide a JW Player.
                const jwStuck = !video.paused && video.readyState === 0 && jwIdle();
                if (jwStuck) {
                    try { if (typeof window.jwplayer === 'function') window.jwplayer().play(); } catch { }
                }
                if (!video.paused && !jwStuck) return;
                if (streamplay && Date.now() - lastZoneAt > 4000) {
                    lastZoneAt = Date.now();
                    clickLeftZone();
                }
                // Primero play(); el botón del reproductor solo si ese intento no arrancó (en Vidrock y otros el botón
                // alterna: pulsarlo justo después de play() volvía a pausar el vídeo).
                if (!triedPlay) {
                    triedPlay = true;
                    const start = video.play();
                    if (start && start.catch) start.catch(() => {});
                    waitUntil = Date.now() + playWait;
                    return;
                }
                triedPlay = false;
                let clicked = false;
                for (const selector of buttons) {
                    const button = document.querySelector(selector);
                    if (button && !blocked(button) && visible(button)) { button.click(); clicked = true; break; }
                }
                // Powvideo: si no hay botón o sigue en «jw-state-idle», clic en el centro del reproductor.
                if (powvideo && (!clicked || jwIdle())) {
                    lastCenterAt = Date.now();
                    clickCenter();
                }
                waitUntil = Date.now() + playWait;
            };
            // Una pausa después de que el vídeo haya reproducido es tuya (o del mando): el arranque automático se acaba ahí.
            // Antes se seguía insistiendo hasta ver dos comprobaciones seguidas reproduciendo, y si pausabas en los primeros
            // segundos (o el reproductor tardaba en avanzar) volvía a dar al play.
            let played = false;
            document.addEventListener('timeupdate', event => {
                const video = event.target;
                if (video instanceof HTMLVideoElement && !video.paused && video.currentTime > 0.5 && video === main()) played = true;
            }, true);
            document.addEventListener('pause', event => {
                const video = event.target;
                if (!(video instanceof HTMLVideoElement) || video.ended || !played || video !== main()) return;
                clearInterval(timer);
                timer = 0;
            }, true);
            const run = () => {
                started = Date.now(); tick = 0; triedPlay = false; playing = 0; lastTime = -1; played = false;
                waitUntil = 0; lastZoneAt = 0; lastCenterAt = 0;
                if (!timer) timer = setInterval(step, 1500);
            };
            run();
            // El escritorio lo vuelve a lanzar cuando desaparece una verificación (hecha en el PC, la tele o el móvil).
            Object.defineProperty(window, '__streamHubAutoPlayAgain', { value: run });
        })()
        """;
}
