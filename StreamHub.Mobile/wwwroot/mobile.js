(() => {
    let innerInitial = window.innerHeight;
    function keyboard() {
        const typing = document.activeElement?.matches('input:not([type=checkbox]):not([type=radio]), textarea');
        if (!typing) innerInitial = window.innerHeight;
        const height = window.visualViewport?.height ?? window.innerHeight;
        document.documentElement.toggleAttribute('data-keyboard-open', !!typing &&
            (innerInitial - height > 130 || window.innerHeight - height > 130));
    }
    window.visualViewport?.addEventListener('resize', keyboard);
    window.addEventListener('resize', keyboard);
    document.addEventListener('focusin', keyboard);
    document.addEventListener('focusout', () => setTimeout(keyboard, 130));
    for (const name of ['load', 'error']) document.addEventListener(name, event => {
        if (event.target.matches?.('.m-poster-art img'))
            event.target.setAttribute('data-image-ready', '');
    }, true);

    const timers = new WeakMap();
    function reveal(frame) {
        frame.removeAttribute('data-controls-hidden');
        clearTimeout(timers.get(frame));
        const video = frame.querySelector('video');
        if (video && !video.paused) timers.set(frame, setTimeout(() =>
            frame.toggleAttribute('data-controls-hidden', !video.paused), 2800));
    }
    function checkIntro(video) {
        for (const button of video.closest('.m-video')?.querySelectorAll('[data-m-skip]') ?? []) {
            const start = Number(button.dataset.mStart), end = Number(button.dataset.mEnd);
            button.hidden = !(end > start && video.currentTime >= start && video.currentTime < end && end <= video.duration);
        }
    }
    function videoEvent(event) {
        const video = event.target;
        if (!(video instanceof HTMLVideoElement)) return;
        const frame = video.closest('.m-video');
        if (!frame) return;
        if (event.type === 'timeupdate') checkIntro(video);
        else reveal(frame);
    }
    for (const name of ['play', 'pause', 'ended', 'timeupdate'])
        document.addEventListener(name, videoEvent, true);

    const hlsAudioVideos = new WeakSet();
    const initializedSubtitles = new WeakSet();
    const subtitleSelector = 'track[data-m-subtitle]';
    function showPreferredSubtitle(track) {
        if (!track?.track || initializedSubtitles.has(track) || !track.closest('.m-video')) return;
        track.track.mode = 'showing';
        initializedSubtitles.add(track);
    }

    new MutationObserver(records => {
        for (const record of records)
            for (const node of record.addedNodes) {
                if (node.matches?.(subtitleSelector)) showPreferredSubtitle(node);
                else node.querySelectorAll?.(subtitleSelector).forEach(showPreferredSubtitle);
            }
    }).observe(document.body, { childList: true, subtree: true });

    function showAudioTracks(video, tracks, selected) {
        const menu = video.closest('.m-playback')?.querySelector('[data-m-audio]');
        if (!menu) return;
        menu.replaceChildren(...tracks.map((track, index) =>
            new Option(track.label || track.language || 'Audio ' + (index + 1), index)));
        menu.value = String(selected);
        menu.parentElement.hidden = tracks.length < 2;
    }
    function updateAudio(video) {
        if (hlsAudioVideos.has(video)) return;
        const tracks = Array.from(video.audioTracks ?? []);
        showAudioTracks(video, tracks, tracks.findIndex(track => track.enabled));
    }
    document.addEventListener('streamhub:hls-audio', event => {
        hlsAudioVideos.add(event.target);
        showAudioTracks(event.target, event.detail.tracks, event.detail.selected);
    });
    document.addEventListener('loadedmetadata', event => {
        const video = event.target;
        if (!(video instanceof HTMLVideoElement) || !video.closest('.m-video')) return;
        showPreferredSubtitle(video.querySelector(subtitleSelector));
        updateAudio(video);
        for (const name of ['addtrack', 'removetrack', 'change'])
            video.audioTracks?.addEventListener(name, () => updateAudio(video));
    }, true);
    document.addEventListener('streamhub:hls-levels', event => {
        const menu = event.target.closest('.m-playback')?.querySelector('[data-m-quality]');
        if (!menu) return;
        const levels = event.detail.filter(level => level.height > 0);
        menu.replaceChildren(new Option('Automática', '-1'),
            ...levels.map(level => new Option(level.height + 'p', level.index)));
        menu.parentElement.hidden = levels.length < 2;
    });
    document.addEventListener('change', event => {
        const menu = event.target;
        const video = menu.closest?.('.m-playback')?.querySelector('video');
        if (!video) return;
        if (menu.matches('[data-m-audio]')) {
            const selected = Number(menu.value);
            if (hlsAudioVideos.has(video))
                video.dispatchEvent(new CustomEvent('streamhub:hls-select-audio', { bubbles: true, detail: selected }));
            else
                Array.from(video.audioTracks ?? []).forEach((track, index) => { track.enabled = index === selected; });
        }
        if (menu.matches('[data-m-quality]'))
            video.dispatchEvent(new CustomEvent('streamhub:hls-select', { bubbles: true, detail: Number(menu.value) }));
    });
    document.addEventListener('pointerdown', event => {
        const frame = event.target.closest?.('.m-video');
        if (frame) reveal(frame);
    });
    document.addEventListener('click', event => {
        const button = event.target.closest?.('[data-m-player],[data-m-skip]');
        const frame = button?.closest('.m-video');
        const video = frame?.querySelector('video');
        if (!video) return;
        reveal(frame);
        if (button.hasAttribute('data-m-skip')) {
            const end = Number(button.dataset.mEnd);
            if (Number.isFinite(end) && end > 0 && end <= video.duration) video.currentTime = end;
            return;
        }
        const action = button.dataset.mPlayer;
        if (action === 'play') {
            if (video.paused) void video.play().catch(() => {});
            else video.pause();
        } else if (action === 'full') {
            if (typeof video.webkitEnterFullscreen === 'function') video.webkitEnterFullscreen();
            else if (typeof video.requestFullscreen === 'function') void video.requestFullscreen().catch(() => {});
        } else if (Number.isFinite(video.duration)) {
            video.currentTime = Math.min(video.duration, Math.max(0, video.currentTime + Number(action)));
        }
    });

    let catalogObserver;
    function observeCatalog(tail, receiver, id, page) {
        catalogObserver?.disconnect();
        if (!tail?.isConnected || typeof IntersectionObserver !== 'function') return;
        const observer = new IntersectionObserver(entries => {
            if (catalogObserver !== observer || !tail.isConnected || !entries.some(entry => entry.isIntersecting)) return;
            observer.disconnect();
            void receiver.invokeMethodAsync('LoadNextCatalogPageAsync', id, page).catch(() => {});
        }, { rootMargin: '0px 0px 240px 0px' });
        catalogObserver = observer;
        observer.observe(tail);
    }

    // A scroll or a second finger cancels the gesture and never selects a card.
    let previewReceiver, hold, pendingClick;
    function cancelHold() {
        clearTimeout(hold?.timer);
        hold = null;
    }
    function previewCard(e) {
        return e.target.closest?.('.m-poster[data-preview-type="movie"],.m-poster[data-preview-type="tv"]');
    }
    document.addEventListener('pointerdown', e => {
        cancelHold();
        pendingClick = null;
        const card = previewCard(e);
        if (!card || !previewReceiver || !e.isPrimary || e.button !== 0) return;
        const timer = setTimeout(() => {
            if (!card.isConnected) return;
            pendingClick = { card, at: performance.now() };
            hold = null;
            previewReceiver.invokeMethodAsync('PreviewAsync', card.dataset.previewType,
                Number(card.dataset.previewId), card.querySelector('.m-poster-name')?.textContent || 'Avance')
                .catch(() => { pendingClick = null; });
        }, 550);
        hold = { timer, x: e.clientX, y: e.clientY };
    }, true);
    document.addEventListener('pointermove', e => {
        if (hold && Math.hypot(e.clientX - hold.x, e.clientY - hold.y) > 10) cancelHold();
    }, true);
    for (const event of ['pointerup','pointercancel','scroll','visibilitychange'])
        document.addEventListener(event, cancelHold, true);
    document.addEventListener('contextmenu', e => { if (previewCard(e)) e.preventDefault(); }, true);
    document.addEventListener('click', e => {
        if (!pendingClick || performance.now() - pendingClick.at > 4000) return;
        if (pendingClick.card === previewCard(e) || e.target.matches?.('.m-preview .m-overlay-scrim')) {
            e.preventDefault();
            e.stopImmediatePropagation();
            pendingClick = null;
        }
    }, true);

    document.addEventListener('load', event => {
        const art = event.target;
        if (!art.matches?.('[data-detail-art]')) return;
        const hero = art.closest('.m-detail-hero');
        if (!hero) return;
        const sample = new Image();
        sample.crossOrigin = 'anonymous';
        sample.onload = () => {
            if (!hero.isConnected || sample.src !== art.src) return;
            const canvas = document.createElement('canvas');
            canvas.width = canvas.height = 12;
            const ctx = canvas.getContext('2d');
            if (!ctx) return;
            ctx.drawImage(sample, 0, 0, 12, 12);
            let pixels;
            try { pixels = ctx.getImageData(0,0,12,12).data; } catch { return; }
            let weight = 0, rgb = [0,0,0];
            for (let i=0; i<pixels.length; i+=4) {
                const [r,g,b] = pixels.subarray(i,i+3);
                const max = Math.max(r,g,b);
                if (max < 40 || Math.min(r,g,b) > 225) continue;
                const w = 1 + (max-Math.min(r,g,b)) ** 2;
                weight += w;
                for(let j=0;j<3;j++) rgb[j] += pixels[i+j]*w;
            }
            if (!weight) return;
            hero.style.setProperty('--art-tone', rgb.map(c=>Math.round(c/weight)).join(','));
        };
        sample.src = art.src;
    }, true);

    // El reproductor de StreamHub (reproductor-propio.js, el de Big Picture y la tele) para el vídeo del móvil: se abre sobre la
    // marca [data-own-direct] que pinta la ficha y lo que pide (un fallo, escuchar la voz) llega a la app por previewReceiver.
    const ownMark = () => document.querySelector('[data-own-direct]');
    window.streamHubOwnHost = {
        get tv() { return !!document.querySelector('.m-app[data-tv="true"]'); },
        speech: () => ownMark()?.dataset.ownSpeech === 'true',
        // Sin pantalla completa de elementos en el WebView de la app: el reproductor ocupa la pantalla y la app gira y esconde
        // las barras. Al cerrarse el reproductor (salir de la ficha) se deshace solo (más abajo).
        fullscreen(root) {
            const box = root.closest('.m-own');
            if (!box) return false;
            setFull(box, !box.classList.contains('m-own--full'));
            return true;
        },
        post(message) {
            const mark = ownMark();
            if (!previewReceiver || !mark || !message?.kind) return;
            if (message.kind === 'streamhub-own-failed')
                previewReceiver.invokeMethodAsync('OwnPlayerFailedAsync', mark.dataset.ownSrc, String(message.reason || '')).catch(() => {});
            else if (message.kind === 'streamhub-own-speech')
                previewReceiver.invokeMethodAsync('OwnPlayerSpeechAsync', mark.dataset.ownSrc).then(result =>
                    window.streamHubOwnPlayer?.receive({ kind: 'streamhub-own-speech-result', id: message.id, ok: !!result?.ok,
                        rate: Number(result?.rate) || 1, shift: Number(result?.shift) || 0 }),
                    () => window.streamHubOwnPlayer?.receive({ kind: 'streamhub-own-speech-result', id: message.id, ok: false }));
        }
    };
    const setFull = (box, on) => {
        box.classList.toggle('m-own--full', on);
        document.documentElement.classList.toggle('m-own-fullscreen', on);
        previewReceiver?.invokeMethodAsync('OwnPlayerFullscreen', on).catch(() => {});
    };
    // La ficha se cierra con el reproductor a pantalla completa: se vuelve a la normal.
    setInterval(() => {
        if (document.documentElement.classList.contains('m-own-fullscreen') && !document.querySelector('.m-own--full .own-player')) {
            document.documentElement.classList.remove('m-own-fullscreen');
            document.querySelectorAll('.m-own--full').forEach(box => box.classList.remove('m-own--full'));
            previewReceiver?.invokeMethodAsync('OwnPlayerFullscreen', false).catch(() => {});
        }
    }, 1000);
    const opened = new WeakSet();
    const openOwn = () => {
        const mark = ownMark();
        if (!mark || opened.has(mark) || !window.streamHubOwnPlayer?.openDirect) return;
        opened.add(mark);
        window.streamHubOwnPlayer.openDirect({
            provider: mark.dataset.playerProvider || '', selection: Number(mark.dataset.playerSelection) || 0,
            src: mark.dataset.ownSrc, original: '', hls: mark.dataset.ownHls === 'true', start: Number(mark.dataset.ownStart) || 0,
            label: mark.dataset.ownLabel || 'StreamHub', title: mark.dataset.ownTitle || ''
        }, mark);
        // En la tele (StreamHub TV) se abre a toda la pantalla con el foco en «Pausa», como en Big Picture. En el móvil, también a toda
        // la pantalla si viene de la página de un servidor (que ya se veía a pantalla completa).
        if (window.streamHubOwnHost.tv || mark.dataset.ownFull === 'true') {
            const box = mark.closest('.m-own');
            if (box) setFull(box, true);
        }
        if (window.streamHubOwnHost.tv) {
            setTimeout(() => mark.parentElement?.querySelector('.own-player [data-own="play"]')?.focus(), 50);
        }
    };
    new MutationObserver(openOwn).observe(document.documentElement, { childList: true, subtree: true });

    window.streamHubMobile = {
        enablePreviews: receiver => {
            previewReceiver = receiver;
            openOwn();
            // Al volver a la app (estaba en segundo plano) se sincroniza al momento con el PC.
            document.addEventListener('visibilitychange', () => {
                if (document.visibilityState === 'visible') receiver.invokeMethodAsync('WakeSync').catch(() => {});
            });
        },
        // «Ver el PC»: un toque en la imagen es un clic en ese punto de la ventana del PC (fracciones de la imagen).
        attachScreen: (image, receiver) => {
            if (!image || image.dataset.screenReady) return;
            image.dataset.screenReady = '1';
            image.addEventListener('click', event => {
                const box = image.getBoundingClientRect();
                if (!box.width || !box.height) return;
                const x = (event.clientX - box.left) / box.width, y = (event.clientY - box.top) / box.height;
                const dot = document.createElement('i');
                dot.className = 'm-screen-tap';
                dot.style.left = (x * 100) + '%'; dot.style.top = (y * 100) + '%';
                image.parentElement.appendChild(dot);
                setTimeout(() => dot.remove(), 700);
                receiver.invokeMethodAsync('ScreenTapAsync', x, y).catch(() => {});
            });
        },
        // Panel táctil del mando: el movimiento del dedo se agrupa cada ~45 ms y la rueda es la franja de la derecha.
        attachPad: (pad, receiver) => {
            if (!pad || pad.dataset.padReady) return;
            pad.dataset.padReady = '1';
            const gesture = (area, kind, scale, tap) => {
                let id = null, lastX = 0, lastY = 0, startedAt = 0, travelled = 0, accX = 0, accY = 0, timer = 0;
                const flush = () => {
                    timer = 0;
                    const dx = Math.round(accX), dy = Math.round(accY);
                    if (!dx && !dy) return;
                    accX -= dx; accY -= dy;
                    receiver.invokeMethodAsync('PadAsync', kind === 'wheel' ? 0 : dx, dy, kind).catch(() => {});
                };
                area.addEventListener('pointerdown', event => {
                    id = event.pointerId; area.setPointerCapture(id);
                    lastX = event.clientX; lastY = event.clientY; startedAt = Date.now(); travelled = 0;
                    event.preventDefault();
                });
                area.addEventListener('pointermove', event => {
                    if (event.pointerId !== id) return;
                    const dx = event.clientX - lastX, dy = event.clientY - lastY;
                    lastX = event.clientX; lastY = event.clientY;
                    travelled += Math.abs(dx) + Math.abs(dy);
                    accX += dx * scale; accY += dy * scale;
                    if (!timer) timer = setTimeout(flush, 45);
                    event.preventDefault();
                });
                const end = event => {
                    if (event.pointerId !== id) return;
                    id = null;
                    flush();
                    if (tap && travelled < 8 && Date.now() - startedAt < 350)
                        receiver.invokeMethodAsync('PadAsync', 0, 0, 'click').catch(() => {});
                };
                area.addEventListener('pointerup', end);
                area.addEventListener('pointercancel', end);
            };
            gesture(pad, 'move', 2.2, true);
            const wheel = pad.parentElement?.querySelector('.m-pad-wheel');
            if (wheel) gesture(wheel, 'wheel', 1.2, false);
        },
        scrollTop: () => window.scrollTo(0, 0),
        pausePlayer: player => player?.querySelector('video')?.pause(),
        observeCatalog
    };
})();
