(() => {
    const receiverId = document.documentElement.dataset.castReceiver;
    const playerSelector = '.inline-playback-screen > video';
    const prepared = new WeakSet();
    let castContext;
    let senderRequested = false;
    let handoff;
    let loading = false;

    function sectionOf(video) {
        return video.closest('[data-playback-session]');
    }

    function prepare(video) {
        if (!(video instanceof HTMLVideoElement)) return;
        const section = sectionOf(video);
        if (!section) return;
        if (!prepared.has(video) && typeof video.webkitShowPlaybackTargetPicker === 'function') {
            video.addEventListener('webkitplaybacktargetavailabilitychanged', event => {
                const button = section.querySelector('[data-airplay]');
                if (button) button.hidden = event.availability !== 'available';
            });
        }
        prepared.add(video);
        if (video.dataset.castMedia) loadCastSender();
        updateCastButtons();
    }

    document.addEventListener('loadedmetadata', event => prepare(event.target), true);
    document.querySelectorAll(playerSelector).forEach(prepare);
    new MutationObserver(records => {
        for (const record of records) {
            if (record.type === 'attributes') {
                prepare(record.target);
                continue;
            }
            for (const node of record.addedNodes) {
                if (!(node instanceof HTMLElement)) continue;
                if (node.matches(playerSelector)) prepare(node);
                node.querySelectorAll(playerSelector).forEach(prepare);
            }
        }
        updateCastButtons();
    }).observe(document.body, { childList: true, subtree: true, attributes: true,
        attributeFilter: ['data-cast-media', 'data-cast-mime'] });

    function updateCastButtons() {
        const state = castContext?.getCastState();
        document.querySelectorAll('[data-chromecast]').forEach(button => {
            const video = button.closest('[data-playback-session]')?.querySelector(playerSelector);
            const available = typeof window.StreamHubAndroid?.postMessage === 'function' ||
                (state && state !== cast.framework.CastState.NO_DEVICES);
            button.hidden = !available || !video?.dataset.castMedia || !video.dataset.castMime;
        });
        document.querySelectorAll('[data-chromecast-stop]').forEach(button => {
            button.hidden = !handoff || button.closest('[data-playback-session]') !== sectionOf(handoff.video);
        });
        document.querySelectorAll('[data-cast-browser]').forEach(button => {
            const video = button.closest('[data-playback-session]')?.querySelector(playerSelector);
            button.hidden = !window.streamHubDesktopPopupGuard ||
                !/^\/(pelicula|serie)\/[1-9]\d{0,9}$/.test(window.location.pathname) ||
                !video?.dataset.castMedia || !video.dataset.castMime;
        });
    }

    document.addEventListener('click', async event => {
        const button = event.target.closest?.('[data-airplay], [data-chromecast], [data-chromecast-stop]');
        const section = button?.closest('[data-playback-session]');
        const video = section?.querySelector(playerSelector);
        if (!video) return;
        if (button.hasAttribute('data-chromecast-stop')) {
            if (handoff && section === sectionOf(handoff.video)) castContext.endCurrentSession(true);
            return;
        }
        if (button.hasAttribute('data-airplay')) {
            video.webkitShowPlaybackTargetPicker?.();
            return;
        }
        if (!video.dataset.castMedia) return;

        const status = section.querySelector('[data-cast-status]');
        try {
            const source = video.dataset.castMedia;
            const url = new URL(source);
            if (url.protocol !== 'https:' || url.username || url.password) return;
            const mime = video.dataset.castMime;
            if (!mime) return;
            const title = section.dataset.playbackTitle || 'StreamHub';
            const position = Number.isFinite(video.currentTime) ? video.currentTime : 0;
            if (typeof window.StreamHubAndroid?.postMessage === 'function') {
                window.StreamHubAndroid.postMessage(JSON.stringify({ url: url.href, mime, title, position: Math.round(position * 1000) }));
                return;
            }
            if (!castContext || loading) return;
            loading = true;
            try {
                if (!castContext.getCurrentSession()) await castContext.requestSession();
                if (!video.isConnected || video.dataset.castMedia !== source || video.dataset.castMime !== mime) return;
                await sendToReceiver(url, mime, title, video, status, position, source);
            } finally {
                loading = false;
            }
        } catch {
            if (status) {
                status.hidden = false;
                status.textContent = 'No se pudo enviar esta fuente al dispositivo.';
            }
        }
    });

    async function sendToReceiver(url, mime, title, video, status, position, source) {
        const session = castContext.getCurrentSession();
        if (!session) return;
        const media = new chrome.cast.media.MediaInfo(url.href, mime);
        const metadata = new chrome.cast.media.GenericMediaMetadata();
        metadata.title = title;
        media.metadata = metadata;
        const request = new chrome.cast.media.LoadRequest(media);
        request.currentTime = position;
        await session.loadMedia(request);
        if (castContext.getCurrentSession() !== session || !video.isConnected ||
            video.dataset.castMedia !== source || video.dataset.castMime !== mime) return;
        handoff = { video, url: url.href, source, mime, status, position, wasPlaying: !video.paused };
        video.pause();
        updateCastButtons();
        if (status) {
            status.hidden = false;
            status.textContent = 'Reproduciendo en Chromecast.';
        }
    }

    function restoreLocalPlayback() {
        const previous = handoff;
        handoff = undefined;
        updateCastButtons();
        if (previous?.status) previous.status.hidden = true;
        if (!previous?.video.isConnected || previous.video.dataset.castMedia !== previous.source ||
            previous.video.dataset.castMime !== previous.mime) return;
        const { video, position, wasPlaying } = previous;
        video.currentTime = position;
        if (wasPlaying) video.play().catch(() => {});
    }

    function loadCastSender() {
        if (senderRequested || !window.isSecureContext || window.streamHubDesktopPopupGuard ||
            window.StreamHubAndroid || !('chrome' in window)) return;
        if (receiverId && !/^[A-F0-9]{8}$/i.test(receiverId)) return;
        senderRequested = true;
        window.__onGCastApiAvailable = available => {
            if (!available) return;
            castContext = cast.framework.CastContext.getInstance();
            castContext.setOptions({ receiverApplicationId: receiverId || chrome.cast.media.DEFAULT_MEDIA_RECEIVER_APP_ID,
                autoJoinPolicy: chrome.cast.AutoJoinPolicy.ORIGIN_SCOPED });
            castContext.addEventListener(cast.framework.CastContextEventType.CAST_STATE_CHANGED, updateCastButtons);
            castContext.addEventListener(cast.framework.CastContextEventType.SESSION_STATE_CHANGED, event => {
                if (event.sessionState === cast.framework.SessionState.SESSION_ENDED) restoreLocalPlayback();
            });
            const remotePlayer = new cast.framework.RemotePlayer();
            const controller = new cast.framework.RemotePlayerController(remotePlayer);
            controller.addEventListener(cast.framework.RemotePlayerEventType.CURRENT_TIME_CHANGED, () => {
                if (handoff && remotePlayer.mediaInfo?.contentId === handoff.url &&
                    Number.isFinite(remotePlayer.currentTime)) handoff.position = remotePlayer.currentTime;
            });
            updateCastButtons();
        };
        const sender = document.createElement('script');
        sender.src = 'https://www.gstatic.com/cv/js/sender/v1/cast_sender.js?loadCastFramework=1';
        sender.async = true;
        document.head.append(sender);
    }
})();
