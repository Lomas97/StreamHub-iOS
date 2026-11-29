(() => {
    const players = new WeakMap();

    function stateFor(media) {
        const section = media.closest('[data-playback-session]');
        const player = section && players.get(section);
        if (!player) return null;
        const session = section.dataset.playbackSession;
        if (player.session !== session) {
            player.session = session;
            player.progress = Number(section.dataset.resumePercent) || 0;
            player.seconds = Number(section.dataset.resumeSeconds) || null;
            player.lastSent = 0;
            player.effective = 0;
            player.sample = null;
            player.finished = false;
            player.duration = undefined;
            player.restored = new WeakSet();
        }
        return player;
    }

    function restore(video) {
        const player = stateFor(video);
        if (!player || player.restored.has(video) || !Number.isFinite(video.duration) || video.duration <= 0) return;
        player.restored.add(video);
        if (player.progress > 0 && player.progress < 95)
            video.currentTime = Math.min(player.seconds ?? video.duration * player.progress / 100, video.duration);
    }

    function report(media, time, duration, force, ended, playing, rate = 1, retry = true) {
        const player = stateFor(media);
        if (!player || player.finished || (!ended && (!Number.isFinite(time) || time <= 0 ||
            !Number.isFinite(duration) || duration <= 0))) return;
        const now = performance.now();
        const sample = player.sample;
        const elapsed = sample ? (now - sample.at) / 1000 : 0;
        const advance = sample ? time - sample.time : 0;
        if (sample?.playing && sample.media === media && elapsed > 0 && elapsed <= 15 &&
            advance > 0 && Math.abs(advance - elapsed * rate) <= Math.max(.35, elapsed * rate * .25)) {
            player.effective += Math.min(elapsed, advance / rate);
        }
        player.sample = { media, at: now, time, playing };
        player.progress = ended ? 100 : Math.min(94.9, time * 100 / duration);
        if (Number.isFinite(time)) player.seconds = time;
        if (!force && player.lastSent && now - player.lastSent < 5000) return;
        player.lastSent = now;
        player.finished = ended;
        const session = player.session;
        void player.callback.invokeMethodAsync('SavePlaybackProgressAsync', session, player.progress, ended, Number.isFinite(time) ? time : null,
            Number.isFinite(duration) ? duration : null, player.effective)
            .then(saved => {
                if (saved !== false || !ended || player.session !== session) return;
                player.finished = false;
                if (retry && media.isConnected)
                    setTimeout(() => {
                        if (media.isConnected && stateFor(media)?.session === session)
                            report(media, time, duration, true, true, false, rate, false);
                    }, 1200);
            })
            .catch(() => { /* The Blazor circuit may have closed. */ });
    }

    function syncVidRift(frame, data, origin) {
        const section = frame.closest('[data-playback-session]');
        if (!section || Number(section.dataset.playbackTmdb) !== Number(data.tmdbId) ||
            section.dataset.playbackType !== data.mediaType ||
            (data.mediaType === 'tv' && (Number(section.dataset.playbackSeason) !== Number(data.season) ||
                Number(section.dataset.playbackEpisode) !== Number(data.episode)))) return;
        const player = stateFor(frame);
        if (!player) return;
        const ended = data.type === 'vidrift:ended';
        if (Number.isFinite(data.duration) && data.duration > 0) {
            player.duration = data.duration;
            if (!player.restored.has(frame)) {
                player.restored.add(frame);
                const position = Math.min(player.seconds ?? data.duration * player.progress / 100, data.duration);
                if (!ended && position > 0 && Number.isFinite(data.currentTime) && Math.abs(position - data.currentTime) > 8) {
                    frame.contentWindow?.postMessage({ type: 'vidrift:resume', currentTime: position }, origin);
                    return;
                }
            }
        }
        if (['vidrift:progress', 'vidrift:paused', 'vidrift:ended'].includes(data.type))
            report(frame, data.currentTime, player.duration, data.type !== 'vidrift:progress', ended,
                data.type === 'vidrift:progress', Number.isFinite(data.speed) && data.speed > 0 ? data.speed : 1);
    }

    for (const type of ['loadedmetadata', 'play', 'timeupdate', 'pause', 'ended', 'seeking', 'waiting']) {
        document.addEventListener(type, event => {
            const video = event.target;
            if (!(video instanceof HTMLVideoElement) || !video.matches('.inline-playback-screen > video')) return;
            if (type === 'loadedmetadata' || type === 'play') restore(video);
            else if (type === 'seeking' || type === 'waiting') {
                const player = stateFor(video);
                if (player) player.sample = null;
            } else if (type !== 'pause' || !video.ended) {
                report(video, video.currentTime, video.duration, type !== 'timeupdate', type === 'ended',
                    !video.paused && !video.seeking, Math.max(.1, video.playbackRate));
            }
        }, true);
    }

    function flushVisiblePlayers() {
        for (const video of document.querySelectorAll('.inline-playback-screen > video'))
            report(video, video.currentTime, video.duration, true, false, !video.paused, Math.max(.1, video.playbackRate));
    }
    window.addEventListener('pagehide', flushVisiblePlayers);
    document.addEventListener('visibilitychange', () => {
        if (document.hidden) flushVisiblePlayers();
    });

    window.addEventListener('message', event => {
        if (event.origin !== 'https://koddo.to' || !window.streamHubDesktopPopupGuard ||
            event.data?.kind !== 'streamhub-koddo-playback') return;
        const frame = [...document.querySelectorAll('iframe[name="streamhub-koddo"][data-player-frame]')]
            .find(candidate => candidate.contentWindow === event.source);
        if (!frame) return;
        const data = event.data;
        const player = stateFor(frame);
        if (!player) return;
        if (data.event === 'ready' && !player.restored.has(frame) && Number.isFinite(data.duration) && data.duration > 0) {
            player.restored.add(frame);
            const seconds = player.seconds ?? data.duration * player.progress / 100;
            if (player.progress > 0 && player.progress < 95 && seconds > 0 && seconds < data.duration)
                frame.contentWindow.postMessage({ kind: 'streamhub-koddo-resume', seconds }, event.origin);
        }
        if (!['timeupdate', 'pause', 'ended'].includes(data.event)) return;
        report(frame, data.time, data.duration, data.event !== 'timeupdate', data.event === 'ended',
            data.playing === true, Number.isFinite(data.rate) && data.rate > 0 ? data.rate : 1);
    });

    window.streamHubPlaybackProgress = {
        register(section, callback) {
            players.set(section, { callback });
            const video = section.querySelector('.inline-playback-screen > video');
            if (video) restore(video);
        },
        syncVidRift
    };
})();
