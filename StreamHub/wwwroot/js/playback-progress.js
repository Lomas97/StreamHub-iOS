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
            player.vidukiSamples = new WeakMap();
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
        if (Number.isFinite(duration) && duration > 0) player.duration = duration;
        if (!force && player.lastSent && now - player.lastSent < 5000) return;
        player.lastSent = now;
        player.finished = ended;
        const session = player.session;
        function retryCompletion() {
            if (!ended || !retry || !media.isConnected || player.session !== session) return;
            setTimeout(() => {
                if (!media.isConnected || stateFor(media)?.session !== session) return;
                player.finished = false;
                report(media, time, duration, true, true, false, rate, false);
            }, 1200);
        }
        void player.callback.invokeMethodAsync('SavePlaybackProgressAsync', session, player.progress, ended, Number.isFinite(time) ? time : null,
            Number.isFinite(duration) ? duration : null, player.effective)
            .then(saved => {
                if (saved === false) retryCompletion();
            }, retryCompletion);
    }

    // El reproductor del proveedor pasó solo al capítulo siguiente (su botón «Siguiente»): StreamHub marca el actual
    // como visto y cambia también de capítulo, para que los subtítulos y el progreso sean los del nuevo.
    function followEpisode(frame, section, data) {
        if (!section || data.mediaType !== 'tv' || section.dataset.playbackType !== 'tv' ||
            Number(section.dataset.playbackTmdb) !== Number(data.tmdbId)) return;
        const season = Number(data.season), episode = Number(data.episode);
        const currentSeason = Number(section.dataset.playbackSeason), currentEpisode = Number(section.dataset.playbackEpisode);
        if (!Number.isInteger(season) || !Number.isInteger(episode)) return;
        const next = (season === currentSeason && episode === currentEpisode + 1) || (season === currentSeason + 1 && episode === 1);
        const player = stateFor(frame);
        if (!next || !player || player.followed === player.session) return;
        player.followed = player.session;
        void player.callback.invokeMethodAsync('ProviderAdvancedAsync', player.session).catch(() => {});
    }

    function syncVidRift(frame, data, origin) {
        const section = frame.closest('[data-playback-session]');
        followEpisode(frame, section, data);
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

    for (const type of ['loadedmetadata', 'play', 'timeupdate', 'pause', 'ended', 'seeking', 'seeked', 'waiting']) {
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

    // Escritorio: la página del servidor dice que no tiene el vídeo. StreamHub lo marca «No disponible» y pasa al siguiente.
    function reportMissing(frame, provider) {
        const player = stateFor(frame);
        const selection = Number(frame.dataset.playerSelection);
        if (player && Number.isSafeInteger(selection) && selection > 0 && provider)
            void player.callback.invokeMethodAsync('ReportEmbedMissingAsync', player.session, selection, provider)
                .catch(() => {});
    }

    window.addEventListener('message', event => {
        if (event.data?.kind !== 'streamhub-frame-missing' || !window.streamHubDesktopPopupGuard) return;
        const frame = [...document.querySelectorAll('iframe[data-player-frame]')]
            .find(candidate => candidate.contentWindow === event.source);
        if (frame?.isConnected) reportMissing(frame, frame.dataset.playerProvider);
    });

    const verification = { callback: null, session: null, listening: false };

    function reportExhausted(frame, provider) {
        const player = stateFor(frame);
        const selection = Number(frame.dataset.playerSelection);
        if (player && Number.isSafeInteger(selection) && selection > 0)
            void player.callback.invokeMethodAsync('ReportEmbedExhaustedAsync', player.session, selection, provider)
                .catch(() => {});
    }

    const nativeChecks = new WeakMap();
    document.addEventListener('play', event => {
        const video = event.target;
        if (!(video instanceof HTMLVideoElement) || !video.matches('.inline-playback-screen > video')) return;
        if (video.dataset.playerProvider === 'hdfull') return;
        const check = {};
        nativeChecks.set(video, check);
        let last = video.currentTime;
        let unhealthy = 0;
        const timer = setInterval(() => {
            if (!video.isConnected || nativeChecks.get(video) !== check || video.paused || video.ended) {
                clearInterval(timer);
                return;
            }
            const advancing = video.currentTime - last >= .1;
            last = video.currentTime;
            const missingVideo = video.readyState >= 2 && video.videoWidth === 0;
            const missingAudio = !video.muted && video.volume > 0 && advancing &&
                typeof video.webkitAudioDecodedByteCount === 'number' && video.webkitAudioDecodedByteCount === 0;
            unhealthy = !video.seeking && (!advancing || missingVideo || missingAudio) ? unhealthy + 1 : 0;
            if (unhealthy < 10) return;
            const player = stateFor(video);
            const selection = Number(video.dataset.playerSelection);
            if (player && selection > 0 && video.dataset.playerProvider)
                void player.callback.invokeMethodAsync('ReportDirectExhaustedAsync',
                    player.session, selection, video.dataset.playerProvider).catch(() => {});
            clearInterval(timer);
        }, 2000);
    }, true);

    // Escritorio: minuto de los reproductores en iframe sin protocolo propio (puente inyectado en los marcos).
    // Al entrar en otro servidor salta al minuto en el que estabas.
    const ownProtocol = new Set(['koddo', 'vidrift', 'viduki', 'cinextream', 'vidzee']);
    window.addEventListener('message', event => {
        const data = event.data;
        if (data?.kind !== 'streamhub-frame-playback' || !window.streamHubDesktopPopupGuard) return;
        const frame = [...document.querySelectorAll('iframe[data-player-frame]')]
            .find(candidate => candidate.contentWindow === event.source);
        if (!frame || ownProtocol.has(frame.dataset.playerProvider)) return;
        const { time, duration } = data;
        if (!Number.isFinite(time) || !Number.isFinite(duration) || time <= 0 || duration < 60 || time > duration + 2) return;
        const player = stateFor(frame);
        if (!player) return;
        if (!player.restored.has(frame)) {
            player.restored.add(frame);
            const target = player.seconds ?? (player.progress > 0 ? duration * player.progress / 100 : 0);
            if (target > 0 && player.progress < 95 && target < duration - 10 && Math.abs(target - time) > 8) {
                player.sample = null;
                frame.contentWindow?.postMessage({ kind: 'streamhub-frame-resume', seconds: target, force: player.forceResume === true }, '*');
                player.forceResume = false;
                return;
            }
        }
        const ended = data.ended === true && time >= duration - 5;
        report(frame, Math.min(time, duration), duration, data.playing !== true || ended, ended, data.playing === true,
            Number.isFinite(data.rate) && data.rate > 0 ? data.rate : 1);
    });

    window.addEventListener('message', event => {
        if (event.origin === 'https://www.viduki.net' &&
            ['viduki:all-servers-failed', 'MEDIA_DATA'].includes(event.data?.type)) {
            const frame = [...document.querySelectorAll('iframe[data-player-provider="viduki"]')]
                .find(candidate => candidate.contentWindow === event.source && new URL(candidate.src).origin === event.origin);
            const section = frame?.closest('[data-playback-session]');
            if (!section) return;
            const { playbackType: type, playbackTmdb: id, playbackSeason: season, playbackEpisode: episode } = section.dataset;
            const path = type === 'tv' ? `/1/tv/${id}/${season}/${episode}` : `/1/movie/${id}`;
            if (!['tv', 'movie'].includes(type) || new URL(frame.src).pathname !== path) return;

            if (event.data.type === 'viduki:all-servers-failed') {
                const media = event.data.media;
                if (event.data.source === 'viduki-api-1' && event.data.status === 404 &&
                    media?.type === type && String(media.tmdbid) === id &&
                    (type !== 'tv' || (String(media.season) === season && String(media.episode) === episode)))
                    reportExhausted(frame, 'viduki');
                return;
            }

            const player = stateFor(frame);
            if (!player) return;
            const previous = player.vidukiSamples.get(frame);
            const now = performance.now();
            if (previous && now - previous.at < 250) return;
            let history = event.data.data;
            if (typeof history === 'string') {
                if (history.length > 65536) return;
                try { history = JSON.parse(history); } catch { return; }
            }
            const item = history?.[id];
            if (item?.type !== type) return;
            const progress = type === 'tv' ? item.episodes?.[`s${season}e${episode}`] : item.progress;
            const time = progress?.watched;
            const duration = progress?.duration;
            if (!Number.isFinite(time) || !Number.isFinite(duration) ||
                time <= 0 || duration <= 0 || time > duration + 2) return;
            player.vidukiSamples.set(frame, { at: now, time });
            if (!previous || Math.abs(time - previous.time) < .05) {
                if (player.sample?.media === frame) player.sample = null;
                return;
            }
            if (Math.abs(time - previous.time) > 5) player.sample = null;
            // MEDIA_DATA contiene historial, sin una señal de fin o pausa de la reproducción.
            report(frame, Math.min(time, duration), duration, false, false, true);
            return;
        }
        if (event.origin === 'https://cinextream.cc') {
            const frame = [...document.querySelectorAll('iframe[data-player-provider="cinextream"]')]
                .find(candidate => candidate.contentWindow === event.source && new URL(candidate.src).origin === event.origin);
            const section = frame?.closest('[data-playback-session]');
            if (!section) return;
            const { playbackType: type, playbackTmdb: id, playbackSeason: season, playbackEpisode: episode } = section.dataset;
            const path = type === 'tv' ? `/api/embed/tv/${id}/${season}/${episode}` : `/api/embed/movie/${id}`;
            if (!['movie', 'tv'].includes(type) || new URL(frame.src).pathname !== path) return;
            let data = event.data;
            if (typeof data === 'string') {
                if (data.length > 1024) return;
                try { data = JSON.parse(data); } catch { return; }
            }
            const player = stateFor(frame);
            if (!player) return;
            if (data?.event === 'player_error' && data.reason === 'all_servers_failed') {
                reportExhausted(frame, 'cinextream');
                return;
            }
            if (data?.event === 'time' && Number.isFinite(data.time) && Number.isFinite(data.duration) &&
                data.time > 0 && data.duration > 0 && data.time <= data.duration + 2) {
                const seek = player.sample?.media === frame && Math.abs(data.time - player.sample.time) > 10;
                if (seek) player.sample = null;
                player.duration = data.duration;
                report(frame, Math.min(data.time, data.duration), data.duration, seek, false, true);
            } else if (data?.event === 'complete' && player.sample?.media === frame &&
                player.duration > 0 && player.sample.time >= player.duration - 5) {
                report(frame, player.duration, player.duration, true, true, false);
            }
            return;
        }
        if (event.origin === 'https://player.vidzee.wtf' && event.data?.type === 'PLAYER_EVENT') {
            const frame = [...document.querySelectorAll('iframe[data-player-provider="vidzee"]')]
                .find(candidate => candidate.contentWindow === event.source &&
                    new URL(candidate.src).origin === event.origin);
            const section = frame?.closest('[data-playback-session]');
            const data = event.data.data;
            if (data) followEpisode(frame, section, data);
            if (!section || !data || Number(section.dataset.playbackTmdb) !== data.tmdbId ||
                section.dataset.playbackType !== data.mediaType ||
                (data.mediaType === 'tv' && (Number(section.dataset.playbackSeason) !== data.season ||
                    Number(section.dataset.playbackEpisode) !== data.episode))) return;
            const { event: action, currentTime, duration } = data;
            if (!Number.isFinite(currentTime) || !Number.isFinite(duration) ||
                duration <= 0 || currentTime < 0 || currentTime > duration + 2 ||
                !['play', 'timeupdate', 'pause', 'seeked', 'ended'].includes(action)) return;
            const ended = action === 'ended';
            if (ended && currentTime < duration - 5) return;
            const player = stateFor(frame);
            if (player && action === 'seeked') player.sample = null;
            report(frame, Math.min(currentTime, duration), duration, action !== 'timeupdate', ended,
                action === 'play' || action === 'timeupdate');
            return;
        }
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

    // Escritorio: el puente de los marcos avisa del capítulo de la dirección del reproductor (vale para todos los
    // servidores, también los que no tienen protocolo propio).
    window.addEventListener('message', event => {
        const data = event.data;
        if (data?.kind !== 'streamhub-frame-episode' || !window.streamHubDesktopPopupGuard) return;
        const frame = [...document.querySelectorAll('iframe[data-player-frame]')]
            .find(candidate => candidate.contentWindow === event.source);
        const section = frame?.closest('[data-playback-session]');
        if (section) followEpisode(frame, section,
            { mediaType: 'tv', tmdbId: section.dataset.playbackTmdb, season: data.season, episode: data.episode });
    });

    window.streamHubPlaybackProgress = {
        // Visor nativo de escritorio: capítulo de la dirección de la página del proveedor.
        followNative(native, data) {
            const section = native?.closest('[data-playback-session]');
            if (section) followEpisode(native, section,
                { mediaType: 'tv', tmdbId: section.dataset.playbackTmdb, season: data.season, episode: data.episode });
        },
        register(section, callback) {
            players.set(section, { callback });
            const video = section.querySelector('.inline-playback-screen > video');
            if (video) restore(video);
        },
        // El marco vuelve a la vista tras intentar el reproductor propio (plan B): se vuelve a llevar al minuto de StreamHub
        // (su página, como LaMovie, recuerda el suyo y lo pone después del nuestro).
        rearm(frame, seconds) {
            const player = stateFor(frame);
            if (!player) return;
            player.restored?.delete(frame);
            if (Number.isFinite(seconds) && seconds > 5) { player.seconds = seconds; player.forceResume = true; }
        },
        checkpoint(section) {
            if (!section?.isConnected) return null;
            const video = section.querySelector('.inline-playback-screen > video');
            const player = stateFor(video ?? section);
            const seconds = video ? video.currentTime : player?.seconds;
            const duration = video ? video.duration : player?.duration;
            if (!Number.isFinite(seconds) || seconds <= 0 || !Number.isFinite(duration) || duration <= 0) return null;
            // Un servidor que acaba de empezar desde el principio (sin llegar a saltar al minuto guardado) no cuenta: al cambiar
            // de servidor se sigue en el minuto guardado (CineJoy → FlyStream empezaba en el segundo 6 en vez del 615).
            // Si el que se deja no llegó a arrancar (se quedó en 0), vale el último minuto bueno de esta sesión, no el guardado
            // al abrir la ficha (Koddo 512 → Mixdrop sin imagen → FrameXTV volvía al 616 de antes).
            const which = [section.dataset.playbackTmdb, section.dataset.playbackSeason, section.dataset.playbackEpisode].join('|');
            const best = section.__streamHubBestCheckpoint?.which === which ? section.__streamHubBestCheckpoint : null;
            if (seconds < 30 && best && best.seconds > seconds + 30 && Math.abs(best.duration - duration) < 120) return { seconds: best.seconds, duration: best.duration, ended: false, effective: best.effective };
            const saved = Number(section.dataset.resumeSeconds) || 0;
            if (seconds < 30 && saved > seconds + 30) return null;
            const result = { seconds, duration, ended: video?.ended ?? player?.finished ?? false, effective: player?.effective ?? 0 };
            section.__streamHubBestCheckpoint = { ...result, which };
            return result;
        },
        syncVidRift,
        reportNative(media, { seconds, duration, paused, ended, rate }) {
            if (!media?.isConnected || !Number.isFinite(seconds) || !Number.isFinite(duration) ||
                seconds <= 0 || duration <= 0 || seconds > duration + 2 ||
                (ended && seconds < duration - 5)) return;
            report(media, Math.min(seconds, duration), duration, paused || ended, ended, !paused && !ended,
                Number.isFinite(rate) && rate > 0 ? rate : 1);
        },
        // Escritorio: con el vídeo ya reproduciendo, el visor oculto comprueba los siguientes servidores (uno a uno).
        verifyServers(callback, request) {
            if (!window.streamHubDesktopPopupGuard || !window.chrome?.webview || !request?.session) return false;
            verification.callback = callback;
            verification.session = request.session;
            if (!verification.listening) {
                verification.listening = true;
                window.chrome.webview.addEventListener('message', ({ data }) => {
                    if (data?.kind !== 'streamhub-server-verified' || data.session !== verification.session) return;
                    void verification.callback?.invokeMethodAsync('ReportServerVerifiedAsync', data.session, data.url, data.state)
                        .catch(() => {});
                });
            }
            window.chrome.webview.postMessage({ kind: 'streamhub-verify-servers', ...request });
            return true;
        },
        missingEmbed(frame) {
            if (frame?.isConnected && frame.dataset.playerProvider)
                reportMissing(frame, frame.dataset.playerProvider);
        },
        failEmbed(frame) {
            if (frame?.isConnected && frame.dataset.playerProvider)
                reportExhausted(frame, frame.dataset.playerProvider);
        }
    };
})();
