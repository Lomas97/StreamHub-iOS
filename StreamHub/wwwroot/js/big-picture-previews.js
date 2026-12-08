(() => {
    const bridge = window.chrome?.webview;
    if (!bridge || window.top !== window) return;

    const card = '.media-card-link[data-preview-type][data-preview-id]';
    const motion = matchMedia('(prefers-reduced-motion: reduce)');
    const keys = new Map();
    let enabled = false;
    let session;
    let youtube;

    function allowed() {
        return enabled && !motion.matches && !document.hidden && !document.fullscreenElement &&
            innerWidth >= 440 && innerHeight >= 300 && !document.querySelector('dialog[open]');
    }

    function close() {
        const previous = session;
        if (!previous) return;
        session = undefined;
        clearTimeout(previous.timer);
        clearTimeout(previous.finish);
        clearTimeout(previous.leave);
        previous.request.abort();
        previous.player?.destroy();
        previous.preview?.remove();
    }

    function inView(link) {
        if (!link.isConnected) return false;
        const rect = link.getBoundingClientRect();
        return rect.width > 0 && rect.height > 0 &&
            rect.bottom > 0 && rect.top < innerHeight && rect.right > 0 && rect.left < innerWidth;
    }

    function arm(link) {
        if (!allowed() || session?.link === link) return;
        close();
        const next = session = { link, request: new AbortController() };
        next.timer = setTimeout(() => start(next), 850);
    }

    async function trailerKey(next) {
        const { previewType: type, previewId: id, previewLanguage: language } = next.link.dataset;
        if (!['movie', 'tv'].includes(type) || !/^[1-9][0-9]{0,9}$/.test(id)) return null;
        const path = `/api/catalogo/${type}/${id}/avance?language=${encodeURIComponent(language || 'es-ES')}`;
        if (keys.has(path)) return keys.get(path);
        const response = await fetch(path, { signal: next.request.signal, redirect: 'error' });
        const key = response.status === 204 ? null : response.ok ? (await response.json()).key : undefined;
        if (key === null || (typeof key === 'string' && /^[a-zA-Z0-9_-]{11}$/.test(key))) {
            if (keys.size >= 80) keys.delete(keys.keys().next().value);
            keys.set(path, key);
            return key;
        }
        return null;
    }

    function youtubeApi() {
        if (typeof window.YT?.Player === 'function') return Promise.resolve(window.YT);
        youtube ??= new Promise((resolve, reject) => {
            const script = document.createElement('script');
            script.src = 'https://www.youtube.com/iframe_api';
            script.async = true;
            const original = window.onYouTubeIframeAPIReady;
            function done(error) {
                clearTimeout(deadline);
                window.onYouTubeIframeAPIReady = original;
                if (error) {
                    script.remove();
                    youtube = undefined;
                    reject(error);
                } else resolve(window.YT);
            }
            const deadline = setTimeout(() => done(new Error('YouTube timeout')), 7000);
            window.onYouTubeIframeAPIReady = () => {
                try { original?.(); } finally { done(); }
            };
            script.onerror = () => done(new Error('YouTube unavailable'));
            document.head.append(script);
        });
        return youtube;
    }

    async function start(next) {
        const stillCurrent = () => session === next && allowed() && inView(next.link);
        const finish = () => { if (session === next) close(); };
        try {
            if (!stillCurrent()) { finish(); return; }
            const key = await trailerKey(next);
            if (!key || !stillCurrent()) { finish(); return; }
            const YT = await youtubeApi();
            if (!stillCurrent()) { finish(); return; }

            const popup = next.preview = document.createElement('aside');
            popup.className = 'bp-preview';
            popup.hidden = true;
            const position = next.link.getBoundingClientRect();
            popup.dataset.side = position.left + position.width / 2 > innerWidth / 2 ? 'left' : 'right';
            const frame = document.createElement('iframe');
            frame.className = 'bp-preview__frame';
            frame.title = 'Miniavance de ' + next.link.getAttribute('aria-label');
            frame.tabIndex = -1;
            frame.allow = 'autoplay';
            frame.referrerPolicy = 'strict-origin-when-cross-origin';
            frame.setAttribute('sandbox', 'allow-scripts allow-same-origin');
            const address = new URL('https://www.youtube-nocookie.com/embed/' + key);
            address.search = new URLSearchParams({
                origin: location.origin, enablejsapi: '1', playsinline: '1', controls: '0',
                disablekb: '1', rel: '0'
            });
            frame.src = address.href;
            const caption = document.createElement('span');
            caption.className = 'bp-preview__caption';
            caption.textContent = frame.title;
            const listen = document.createElement('button');
            listen.type = 'button';
            listen.className = 'btn-tv sutil bp-preview__listen';
            listen.dataset.nav = '';
            listen.textContent = 'Escuchar avance';
            listen.hidden = true;
            listen.addEventListener('click', () => {
                if (!stillCurrent() || !next.player) { finish(); return; }
                listen.hidden = true;
                next.clicked = true;
                playWithSound(next.player);
            });
            popup.append(frame, caption, listen);
            document.body.append(popup);
            next.finish = setTimeout(finish, 7500);
            function playWithSound(player) {
                player.setVolume(45);
                player.unMute();
                player.playVideo();
            }
            next.player = new YT.Player(frame, { events: {
                onReady(event) {
                    if (!stillCurrent()) { finish(); return; }
                    // Reveal the visible player before requesting autoplay.
                    popup.hidden = false;
                    requestAnimationFrame(() => {
                        if (!stillCurrent()) { finish(); return; }
                        playWithSound(event.target);
                    });
                },
                onStateChange(event) {
                    if (session !== next) return;
                    if (event.data === YT.PlayerState.PLAYING && !next.playing) {
                        next.playing = true;
                        listen.hidden = true;
                        clearTimeout(next.finish);
                    }
                    if (event.data === YT.PlayerState.ENDED) finish();
                },
                onAutoplayBlocked() {
                    if (!stillCurrent() || next.clicked) { finish(); return; }
                    listen.hidden = false;
                    next.needsGesture = true;
                    clearTimeout(next.finish);
                    next.finish = setTimeout(finish, 12000);
                },
                onError: finish
            }});
            popup.addEventListener('pointerenter', () => clearTimeout(next.leave));
            popup.addEventListener('pointerleave', finish);
        } catch { finish(); }
    }

    document.addEventListener('pointerover', event => {
        const link = event.pointerType === 'mouse' ? event.target.closest?.(card) : null;
        if (link) arm(link);
    });
    document.addEventListener('pointerout', event => {
        if (event.pointerType !== 'mouse' || !session || !session.link.contains(event.target) ||
            session.link.contains(event.relatedTarget) || session.preview?.contains(event.relatedTarget)) return;
        const previous = session;
        clearTimeout(previous.leave);
        previous.leave = setTimeout(() => { if (session === previous) close(); }, previous.needsGesture ? 900 : 120);
    });
    document.addEventListener('focusin', event => {
        const link = event.target.closest?.(card);
        if (link) arm(link);
        else if (!session?.preview?.contains(event.target)) close();
    });
    document.addEventListener('focusout', event => {
        if (session?.link === event.target && !session.preview?.contains(event.relatedTarget)) close();
    });
    document.addEventListener('pointerdown', event => {
        if (!session?.preview?.contains(event.target)) close();
    }, true);
    document.addEventListener('visibilitychange', close);
    document.addEventListener('fullscreenchange', close);
    window.addEventListener('blur', close);
    window.addEventListener('pagehide', close);
    window.addEventListener('resize', close);
    window.addEventListener('scroll', () => {
        if (session && !inView(session.link)) close();
    }, { capture: true, passive: true });
    motion.addEventListener('change', close);
    document.addEventListener('keydown', event => {
        if (['Escape', 'F10', 'F11'].includes(event.key)) close();
    }, true);
    new MutationObserver(() => {
        if (session && (!allowed() || !session.link.isConnected)) close();
    }).observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['open'] });
    bridge.addEventListener('message', event => {
        if (event.data?.kind !== 'streamhub-desktop-settings') return;
        enabled = event.data.active === true && event.data.ReduceMotion !== true;
        if (!enabled) close();
    });
})();
