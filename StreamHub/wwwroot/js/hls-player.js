(() => {
    const sessions = new WeakMap();
    const vivariumSources = new WeakMap();
    let library;
    const libraryUrl = 'https://cdn.jsdelivr.net/npm/hls.js@1.6.15/dist/hls.min.js';

    function loadLibrary() {
        if (window.Hls) return Promise.resolve(window.Hls);
        library ??= new Promise((resolve, reject) => {
            const script = document.createElement('script');
            script.src = libraryUrl;
            script.onerror = () => {
                script.remove();
                library = undefined;
                reject(new Error('No se pudo cargar hls.js.'));
            };
            script.onload = () => window.Hls ? resolve(window.Hls) : reject(new Error('hls.js no está disponible.'));
            document.head.append(script);
        });
        return library;
    }

    function stop(video) {
        sessions.get(video)?.engine?.destroy();
        sessions.get(video)?.events.abort();
        sessions.delete(video);
    }

    function trackLanguage(track) {
        return String(track?.lang || track?.language || track?.name || '').trim().toLowerCase();
    }

    function isLanguage(track, kind) {
        const value = trackLanguage(track);
        if (!value) return false;
        if (kind === 'es') {
            return /^(es|spa)([-_ ]|$)/.test(value) || /\b(spanish|español|espanol|castellano|latino)\b/.test(value);
        }
        return /^(en|eng)([-_ ]|$)/.test(value) || /\b(english|inglés|ingles)\b/.test(value);
    }

    function pickKoddoAudio(engine, video, state) {
        if (state.audioManual || video.dataset.playerProvider !== 'koddo' || !engine.audioTracks?.length) return;
        let target = engine.audioTracks.findIndex(track => isLanguage(track, 'es'));
        if (target < 0) target = engine.audioTracks.findIndex(track => isLanguage(track, 'en'));
        if (target >= 0 && target !== engine.audioTrack) engine.audioTrack = target;
    }

    async function attach(video, url, report, ready) {
        stop(video);
        const state = { events: new AbortController() };
        sessions.set(video, state);
        video.removeAttribute('src');
        video.load();
        const options = { signal: state.events.signal };
        if (report) {
            video.addEventListener('timeupdate', () => {
                if (video.currentTime > 0 && !video.paused) report('Vídeo reproduciéndose dentro de StreamHub.');
            }, options);
        }
        function fail(message) {
            if (sessions.get(video) !== state) return;
            if (report) report(message);
            else video.dispatchEvent(new Event('error'));
        }
        if (video.canPlayType('application/vnd.apple.mpegurl')) {
            if (report) video.addEventListener('error', () => fail(
                `HLS nativo: el navegador no pudo abrir el vídeo (error ${video.error?.code ?? 'desconocido'}).`), options);
            video.src = url;
            ready?.(null);
            if (report) report('HLS nativo cargado. Pulsa Play.');
            return;
        }
        try {
            const Hls = await loadLibrary();
            if (sessions.get(video) !== state || !video.isConnected) return;
            if (!Hls.isSupported()) {
                fail('Este navegador no admite HLS nativo ni Media Source Extensions.');
                return;
            }
            const engine = state.engine = new Hls();
            const reportAudio = () => video.dispatchEvent(new CustomEvent('streamhub:hls-audio', {
                bubbles: true,
                detail: {
                    selected: engine.audioTrack,
                    tracks: engine.audioTracks.map(track => ({ label: track.name, language: track.lang }))
                }
            }));
            const reportSubtitles = () => video.dispatchEvent(new CustomEvent('streamhub:hls-subtitles', {
                bubbles: true,
                detail: {
                    selected: engine.subtitleTrack,
                    active: !!engine.subtitleDisplay,
                    tracks: (engine.subtitleTracks ?? []).map(track => ({
                        label: track.name || track.lang || 'Subtítulos', language: track.lang
                    }))
                }
            }));
            engine.on(Hls.Events.AUDIO_TRACKS_UPDATED, () => {
                reportAudio();
                pickKoddoAudio(engine, video, state);
            });
            engine.on(Hls.Events.AUDIO_TRACK_SWITCHED, reportAudio);
            engine.on(Hls.Events.SUBTITLE_TRACKS_UPDATED, reportSubtitles);
            engine.on(Hls.Events.SUBTITLE_TRACK_SWITCH ?? 'hlsSubtitleTrackSwitch', reportSubtitles);
            engine.on(Hls.Events.MANIFEST_PARSED, () => {
                if (report) report('Manifiesto HLS reconocido. Pulsa Play.');
                video.dispatchEvent(new CustomEvent('streamhub:hls-levels', {
                    bubbles: true,
                    detail: engine.levels.map((level, index) => ({
                        index, height: level.height, bitrate: level.bitrate
                    }))
                }));
                pickKoddoAudio(engine, video, state);
                reportSubtitles();
            });
            engine.on(Hls.Events.ERROR, (_, data) => {
                if (!data.fatal) return;
                const stage = /^[a-zA-Z]+$/.test(data.details) ? data.details : 'desconocida';
                const status = Number(data.response?.code);
                fail(`HLS falló en ${stage}${status > 0 ? ` (HTTP ${status})` : ''}.`);
                stop(video);
            });
            ready?.(engine);
            engine.loadSource(url);
            engine.attachMedia(video);
        } catch (error) {
            fail(error.message === 'No se pudo cargar hls.js.' ? error.message : 'No se pudo iniciar el reproductor HLS.');
        }
    }

    function applyTo(node, initialize) {
        if (!(node instanceof HTMLElement)) return;
        if (node.matches('video[data-hls-url], video[data-vivarium-video], video[data-resolved-video]')) initialize(node);
        node.querySelectorAll('video[data-hls-url], video[data-vivarium-video], video[data-resolved-video]').forEach(initialize);
    }

    document.addEventListener('streamhub:hls-select', event => {
        const engine = sessions.get(event.target)?.engine;
        const index = event.detail;
        if (engine && Number.isInteger(index) && index >= -1 && index < engine.levels.length)
            engine.nextLevel = index;
    });

    document.addEventListener('streamhub:hls-select-audio', event => {
        const session = sessions.get(event.target);
        const engine = session?.engine;
        const index = event.detail;
        if (session) session.audioManual = true;
        if (engine && Number.isInteger(index) && index >= 0 && index < engine.audioTracks.length) {
            engine.audioTrack = index;
            event.target.dataset.audioManual = 'true';
        } else if (Number.isInteger(index) && index >= 0) {
            Array.from(event.target.audioTracks ?? []).forEach((track, position) => {
                track.enabled = position === index;
            });
        }
    });

    document.addEventListener('streamhub:hls-select-subtitle', event => {
        const engine = sessions.get(event.target)?.engine;
        const index = event.detail;
        if (engine && Number.isInteger(index) && index >= -1 && index < (engine.subtitleTracks?.length ?? 0)) {
            engine.subtitleTrack = index;
            engine.subtitleDisplay = index >= 0;
        }
    });

    function autoAttach(video) {
        if (video.dataset.hlsUrl && !sessions.has(video)) {
            const status = video.closest('[data-vivarium-hls]')?.querySelector('[data-vivarium-status]');
            void attach(video, video.dataset.hlsUrl, status ? message => { status.textContent = message; } : undefined);
        }
    }

    new MutationObserver(records => {
        for (const record of records) {
            for (const node of record.removedNodes) applyTo(node, video => {
                if (video.isConnected) return;
                stop(video);
                const selection = selections.get(video.closest('[data-resolved-streams]'));
                selection?.events.abort();
                selection?.subtitleRequest?.abort();
            });
            for (const node of record.addedNodes) applyTo(node, autoAttach);
        }
    }).observe(document.body, { childList: true, subtree: true });
    document.querySelectorAll('video[data-hls-url]').forEach(autoAttach);

    document.addEventListener('click', event => {
        const sourceButton = event.target.closest?.('[data-vivarium-source-play]');
        if (sourceButton) {
            const section = sourceButton.closest('[data-vivarium-events]');
            const source = vivariumSources.get(section)?.[Number(section.querySelector('[data-vivarium-source]').value)];
            const probe = section.parentElement.querySelector('[data-vivarium-hls]');
            if (source && probe) playVivarium(probe, source.url);
            return;
        }
        const inspect = event.target.closest?.('[data-vivarium-event-inspect]');
        if (inspect) {
            const section = inspect.closest('[data-vivarium-events]');
            const input = section.querySelector('[data-vivarium-event-body]');
            const report = section.querySelector('[data-vivarium-event-report]');
            if (input.value.length > 262144) {
                report.textContent = 'La captura supera 256 KB. Pega solo los primeros eventos completos.';
                return;
            }
            const { summary, sources } = readEvents(input.value);
            vivariumSources.set(section, sources);
            const select = section.querySelector('[data-vivarium-source]');
            select.replaceChildren(...sources.map((source, index) => new Option(
                `${source.provider} · ${source.quality} · Fuente ${index + 1}`, String(index))));
            section.querySelector('[data-vivarium-event-selector]').hidden = sources.length === 0;
            report.textContent = summary;
            input.value = '';
            return;
        }
        const button = event.target.closest?.('[data-vivarium-play]');
        const probe = button?.closest('[data-vivarium-hls]');
        if (!probe) return;
        const input = probe.querySelector('[data-vivarium-manifest]');
        const report = message => { probe.querySelector('[data-vivarium-status]').textContent = message; };
        const manifest = input.value.trim();
        let parsed;
        try { parsed = new URL(manifest); } catch { /* Se informa abajo. */ }
        if (!parsed || manifest.length > 4096 || parsed.protocol !== 'https:' || parsed.port || parsed.username || parsed.password || parsed.hash ||
            !/^[a-z0-9-]+\.itsmeowenthankyouforyourservice\.online$/.test(parsed.hostname) ||
            !/^\/api\/cs\/[a-zA-Z0-9_-]+\/master\.m3u8$/.test(parsed.pathname)) {
            report('Pega una URL HTTPS vigente del manifiesto de Vivarium que ya reproduzca en el navegador.');
            return;
        }
        input.value = '';
        playVivarium(probe, manifest);
    });

    const selections = new WeakMap();

    function fill(menu, items, selected) {
        menu.replaceChildren(...items.map(([label, value]) => new Option(label, value)));
        menu.value = selected;
        menu.parentElement.hidden = items.length < 2;
    }

    document.addEventListener('change', event => {
        const menu = event.target;
        const panel = menu.closest?.('[data-resolved-streams]');
        if (!panel) return;
        const state = selections.get(panel);
        if (menu.matches('[data-stream-source]')) {
            if (menu.value !== '') selectStream(panel, Number(menu.value));
        } else if (state && menu.matches('[data-stream-audio]')) {
            if (state.engine) state.engine.audioTrack = Number(menu.value);
            else Array.from(state.video.audioTracks ?? []).forEach((track, index) => {
                track.enabled = index === Number(menu.value);
            });
        } else if (state?.engine && menu.matches('[data-stream-quality]')) {
            state.engine.currentLevel = Number(menu.value);
        } else if (state && menu.matches('[data-stream-subtitle]')) {
            void selectSubtitle(state, menu.value);
        }
    });

    function selectStream(panel, index) {
        const source = JSON.parse(panel.dataset.streamSources)[index];
        if (!source) return;
        const video = panel.querySelector('video');
        const report = message => { panel.querySelector('[data-stream-status]').textContent = message; };
        if (source.expirationTime && Date.parse(source.expirationTime) <= Date.now()) {
            report('La fuente ha caducado. Vuelve a abrir la ficha para solicitar enlaces vigentes.');
            return;
        }
        const previous = selections.get(panel);
        previous?.events.abort();
        previous?.subtitleRequest?.abort();
        const time = video.currentTime;
        video.pause();
        stop(video);
        video.querySelectorAll('track').forEach(track => track.remove());
        const state = { video, source, report, events: new AbortController(), engine: null };
        selections.set(panel, state);
        const on = { signal: state.events.signal };
        const audio = panel.querySelector('[data-stream-audio]');
        const quality = panel.querySelector('[data-stream-quality]');
        const subtitles = panel.querySelector('[data-stream-subtitle]');
        fill(audio, [], '');
        fill(quality, [], '');
        const subtitleOptions = integrated => [
            ['Desactivados', 'off'],
            ...integrated,
            ...(source.subtitleTracks ?? []).flatMap((track, i) => track.url ? [[track.label, 'external:' + i]] : [])
        ];
        fill(subtitles, subtitleOptions([]), 'off');
        video.addEventListener('loadedmetadata', () => {
            if (time > 0 && Number.isFinite(video.duration) && time < video.duration) video.currentTime = time;
            void video.play().catch(() => {});
        }, { ...on, once: true });
        const nativeTracks = () => {
            if (state.engine) return;
            const tracks = Array.from(video.audioTracks ?? []);
            fill(audio, tracks.map((track, i) => [track.label || track.language || 'Audio ' + (i + 1), i]),
                String(tracks.findIndex(track => track.enabled)));
            const text = Array.from(video.textTracks).flatMap((track, i) =>
                ['subtitles', 'captions'].includes(track.kind) && track !== state.externalTrack?.track
                    ? [[track.label || track.language || 'Subtítulos ' + (i + 1), 'native:' + i]] : []);
            fill(subtitles, subtitleOptions(text), subtitles.value || 'off');
        };
        video.audioTracks?.addEventListener('addtrack', nativeTracks, on);
        video.textTracks.addEventListener('addtrack', nativeTracks, on);
        video.addEventListener('loadedmetadata', nativeTracks, on);
        if (source.streamType === 0) {
            void attach(video, source.url, report, engine => {
                if (!engine) return;
                state.engine = engine;
                const events = window.Hls.Events;
                engine.on(events.MANIFEST_PARSED, () => {
                    fill(quality, [['Automática', -1], ...engine.levels.map((level, i) =>
                        [level.height ? level.height + 'p' : 'Nivel ' + (i + 1), i])], '-1');
                });
                engine.on(events.AUDIO_TRACKS_UPDATED, () => {
                    fill(audio, engine.audioTracks.map((track, i) => [track.name || track.lang, i]), String(engine.audioTrack));
                });
                engine.on(events.AUDIO_TRACK_SWITCHED, (_, data) => { audio.value = String(data.id); });
                engine.on(events.SUBTITLE_TRACKS_UPDATED, () => {
                    fill(subtitles, subtitleOptions(engine.subtitleTracks.map((track, i) =>
                        [track.name || track.lang, 'hls:' + i])), subtitles.value || 'off');
                });
            });
        } else {
            video.addEventListener('error', () => report('El navegador no pudo reproducir el MP4.'), on);
            report('');
            video.src = source.url;
        }
    }

    async function selectSubtitle(state, value) {
        state.subtitleRequest?.abort();
        state.externalTrack?.remove();
        state.externalTrack = null;
        if (state.engine) {
            state.engine.subtitleTrack = value.startsWith('hls:') ? Number(value.slice(4)) : -1;
            state.engine.subtitleDisplay = value.startsWith('hls:');
        } else {
            Array.from(state.video.textTracks).forEach((track, i) => {
                if (['captions', 'subtitles'].includes(track.kind))
                    track.mode = value === 'native:' + i ? 'showing' : 'disabled';
            });
        }
        if (!value.startsWith('external:')) return;
        const source = state.source.subtitleTracks[Number(value.slice(9))];
        if (!source?.url) return;

        const request = state.subtitleRequest = new AbortController();
        let objectUrl;
        try {
            const response = await fetch(source.url, { credentials: 'omit', signal: request.signal });
            if (!response.ok) throw new Error();
            let text = (await response.text()).replace(/^\uFEFF/, '');
            if (request.signal.aborted || !state.video.isConnected) return;
            if (!/^WEBVTT(?:\s|$)/.test(text)) {
                if (!/\d{2}:\d{2}:\d{2}[,.]\d{3} --> /.test(text)) throw new Error();
                text = 'WEBVTT\n\n' + text.replace(/(\d{2}:\d{2}:\d{2}),(\d{3})/g, '$1.$2');
            }
            objectUrl = URL.createObjectURL(new Blob([text], { type: 'text/vtt' }));
            const track = state.externalTrack = document.createElement('track');
            track.kind = 'subtitles';
            track.label = source.label;
            track.srclang = source.language || 'und';
            track.src = objectUrl;
            for (const event of ['load', 'error'])
                track.addEventListener(event, () => URL.revokeObjectURL(objectUrl), { once: true });
            request.signal.addEventListener('abort', () => URL.revokeObjectURL(objectUrl), { once: true });
            state.video.append(track);
            track.track.mode = 'showing';
        } catch {
            if (!request.signal.aborted) state.report('No se pudo cargar la pista de subtítulos.');
        }
    }

    function playVivarium(probe, manifest) {
        const report = message => { probe.querySelector('[data-vivarium-status]').textContent = message; };
        const video = probe.querySelector('[data-vivarium-video]');
        video.hidden = false;
        report('Cargando el manifiesto y los segmentos directamente desde el navegador…');
        void attach(video, manifest, report);
    }

    function readEvents(body) {
        const summaries = new Set();
        const sources = new Map();
        let fragments = [], unknown = 0, count = 0;
        function flush() {
            if (fragments.length === 0) return;
            const data = fragments.join('\n');
            fragments = [];
            count++;
            if (data === '[DONE]') return;
            try {
                const shape = (item, depth = 0) => {
                    if (item === null) return 'null';
                    if (typeof item !== 'object' || depth >= 6) return typeof item;
                    if (Array.isArray(item)) return '[' + [...new Set(item.slice(0, 3).map(value => shape(value, depth + 1)))].join(' | ') + ']';
                    return '{' + Object.entries(item).slice(0, 16).map(([key, value]) =>
                        (/^[a-zA-Z_][a-zA-Z0-9_-]{0,31}$/.test(key) ? key : '[clave]') + ': ' + shape(value, depth + 1)
                    ).join(', ') + '}';
                };
                const parsed = JSON.parse(data);
                summaries.add(shape(parsed));
                if (Array.isArray(parsed?.streams)) {
                    for (const stream of parsed.streams) {
                        // El flujo observado publica rutas relativas con el enlace temporal ya emitido.
                        if (stream?.type !== 'hls' || typeof stream.url !== 'string' ||
                            !stream.url.startsWith('/api/c?t=') || stream.url.length > 4096 ||
                            !/^\/api\/c\?t=[A-Za-z0-9._~%+=/\-]+$/.test(stream.url))
                            continue;
                        const url = 'https://vivarium.st' + stream.url;
                        if (sources.size >= 40 || sources.has(url)) continue;
                        const provider = typeof stream.provider === 'string' && /^[A-Za-z0-9 _-]{1,24}$/.test(stream.provider)
                            ? stream.provider : 'Vivarium';
                        const quality = typeof stream.quality === 'string' && /^(?:\d{3,4}p|4K)$/i.test(stream.quality)
                            ? stream.quality : 'Calidad sin indicar';
                        sources.set(url, { url, provider, quality });
                    }
                }
            } catch {
                unknown++;
            }
        }

        for (const line of body.split(/\r\n|\r|\n/)) {
            if (line === '') flush();
            else if (line.startsWith('data:')) fragments.push(line.slice(5).replace(/^ /, ''));
        }
        flush();

        if (count === 0) {
            try {
                fragments = [JSON.stringify(JSON.parse(body))];
                flush();
            } catch {
                return { summary: 'No se encontraron eventos data: ni un documento JSON.', sources: [] };
            }
        }
        const summary = [`Bloques: ${count}. Bloques no JSON: ${unknown}. Fuentes HLS: ${sources.size}.`,
            ...[...summaries].slice(0, 10)].join('\n').slice(0, 6000);
        return { summary, sources: [...sources.values()] };
    }
})();
