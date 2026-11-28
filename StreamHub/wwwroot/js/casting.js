(() => {
    const receiverId = document.documentElement.dataset.castReceiver;
    const playerSelector = '.inline-playback-screen > video';
    const prepared = new WeakSet();
    let castContext;
    let senderRequested = false;

    function sectionOf(video) {
        return video.closest('[data-playback-session]');
    }

    function prepare(video) {
        if (!(video instanceof HTMLVideoElement) || prepared.has(video)) return;
        const section = sectionOf(video);
        if (!section) return;
        prepared.add(video);
        if (typeof video.webkitShowPlaybackTargetPicker === 'function') {
            video.addEventListener('webkitplaybacktargetavailabilitychanged', event => {
                const button = section.querySelector('[data-airplay]');
                if (button) button.hidden = event.availability !== 'available';
            });
        }
        if (video.dataset.castMedia) loadCastSender();
        updateCastButtons();
    }

    document.addEventListener('loadedmetadata', event => prepare(event.target), true);
    document.querySelectorAll(playerSelector).forEach(prepare);
    new MutationObserver(records => {
        for (const record of records)
            for (const node of record.addedNodes) {
                if (!(node instanceof HTMLElement)) continue;
                if (node.matches(playerSelector)) prepare(node);
                node.querySelectorAll(playerSelector).forEach(prepare);
            }
    }).observe(document.body, { childList: true, subtree: true });

    function updateCastButtons() {
        const state = castContext?.getCastState();
        document.querySelectorAll('[data-chromecast]').forEach(button => {
            const video = button.closest('[data-playback-session]')?.querySelector(playerSelector);
            const available = typeof window.StreamHubAndroid?.postMessage === 'function' ||
                (state && state !== cast.framework.CastState.NO_DEVICES);
            button.hidden = !available || !video?.dataset.castMedia;
        });
    }

    document.addEventListener('click', async event => {
        const button = event.target.closest?.('[data-airplay], [data-chromecast]');
        const section = button?.closest('[data-playback-session]');
        const video = section?.querySelector(playerSelector);
        if (!video) return;
        if (button.hasAttribute('data-airplay')) {
            video.webkitShowPlaybackTargetPicker?.();
            return;
        }
        if (!video.dataset.castMedia) return;

        const status = section.querySelector('[data-cast-status]');
        try {
            const url = new URL(video.dataset.castMedia);
            if (url.protocol !== 'https:' || url.username || url.password) return;
            const mime = video.dataset.hlsUrl ? 'application/x-mpegURL' : 'video/mp4';
            const title = section.dataset.playbackTitle || 'StreamHub';
            const position = Number.isFinite(video.currentTime) ? video.currentTime : 0;
            if (typeof window.StreamHubAndroid?.postMessage === 'function') {
                window.StreamHubAndroid.postMessage(JSON.stringify({ url: url.href, mime, title, position: Math.round(position * 1000) }));
                return;
            }
            if (!castContext) return;
            if (!castContext.getCurrentSession()) await castContext.requestSession();
            const session = castContext.getCurrentSession();
            if (!session) return;
            const media = new chrome.cast.media.MediaInfo(url.href, mime);
            const metadata = new chrome.cast.media.GenericMediaMetadata();
            metadata.title = title;
            media.metadata = metadata;
            const request = new chrome.cast.media.LoadRequest(media);
            request.currentTime = position;
            await session.loadMedia(request);
            video.pause();
            if (status) {
                status.hidden = false;
                status.textContent = 'Reproduciendo en Chromecast.';
            }
        } catch {
            if (status) {
                status.hidden = false;
                status.textContent = 'No se pudo enviar esta fuente al dispositivo.';
            }
        }
    });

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
            updateCastButtons();
        };
        const sender = document.createElement('script');
        sender.src = 'https://www.gstatic.com/cv/js/sender/v1/cast_sender.js?loadCastFramework=1';
        sender.async = true;
        document.head.append(sender);
    }
})();
