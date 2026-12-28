(() => {
    const origin = 'https://embed.vidrift.net';
    const fields = { audio: 'audios', subtitle: 'subtitles', source: 'sources', server: 'servers' };
    const awaiting = new WeakMap();
    const preferences = new WeakMap();
    const captionClocks = new WeakMap();

    function updateCaptions(frame, data) {
        if (!['vidrift:state', 'vidrift:progress', 'vidrift:paused', 'vidrift:unpaused', 'vidrift:ended'].includes(data.type) ||
            !Number.isFinite(data.currentTime)) return;
        const layer = frame.parentElement.querySelector('[data-subdl-cues]');
        if (!layer) return;
        let clock = captionClocks.get(frame);
        if (!clock || clock.layer !== layer) {
            clock = { layer, cues: JSON.parse(layer.dataset.subdlCues), playing: false, rate: 1, scheduled: false };
            captionClocks.set(frame, clock);
        }
        clock.position = data.currentTime;
        clock.timestamp = performance.now();
        if (Number.isFinite(data.speed)) clock.rate = data.speed;
        if (typeof data.paused === 'boolean') clock.playing = !data.paused;
        if (data.type === 'vidrift:progress' || data.type === 'vidrift:unpaused') clock.playing = true;
        if (data.type === 'vidrift:paused' || data.type === 'vidrift:ended') clock.playing = false;

        if (clock.scheduled) return;
        clock.scheduled = true;
        function paint(now) {
            if (!frame.isConnected || !layer.isConnected) return;
            const enabled = controlsFor(frame)?.querySelector('[data-subdl-enabled]')?.checked;
            const offset = Number(frame.closest('.inline-playback')?.querySelector('[data-subtitle-offset]')?.value) || 0;
            const time = clock.position + (clock.playing ? (now - clock.timestamp) / 1000 * clock.rate : 0) -
                Math.max(-30, Math.min(30, offset));
            const cue = enabled && clock.cues.find(item => time >= item.start && time < item.end);
            layer.firstElementChild.textContent = cue ? cue.text : '';
            if (clock.playing) requestAnimationFrame(paint);
            else clock.scheduled = false;
        }
        requestAnimationFrame(paint);
    }

    function normalize(label) {
        return label.toLowerCase().normalize('NFD').replace(/\p{M}/gu, '');
    }

    function matchesAudio(option, preference, original) {
        const label = normalize(option.label);
        const value = normalize(option.value);
        if (preference === 'es-MX')
            return /\b(latino|latam|latin america[n]?|latinoamerica)\b/.test(label) || /^(es-mx|es-419)$/.test(value);
        if (preference === 'es-ES')
            return /\b(castellano|castilian|spain|espana)\b/.test(label) || value === 'es-es' ||
                original?.toLowerCase().split('-')[0] === 'es' && /^(spanish|espanol|es)$/.test(label);
        if (preference !== 'en-US') return false;
        if (/\b(original|original audio)\b/.test(label)) return true;
        if (!original || !/^[a-z]{2,3}$/i.test(original)) return false;
        if (value === original.toLowerCase()) return true;
        return ['es', 'en', original].some(locale => {
            const name = new Intl.DisplayNames([locale], { type: 'language' }).of(original);
            const words = label.split(/[^\p{L}\p{N}]+/u);
            return name && name !== original && words.includes(normalize(name));
        });
    }

    function items(values) {
        return Array.isArray(values) ? values.slice(0, 100).filter(option =>
            option && typeof option.value === 'string' && typeof option.label === 'string') : [];
    }

    function preferencesFor(frame) {
        let state = preferences.get(frame);
        if (!state) preferences.set(frame, state = { attempts: new Map() });
        return state;
    }

    function send(frame, message) {
        frame.contentWindow?.postMessage(message, origin);
    }

    function applyPreference(frame, data) {
        const preference = frame.dataset.playbackLanguage;
        const original = frame.dataset.originalLanguage;
        const state = preferencesFor(frame);
        const audioOptions = items(data.audios);
        const sourceOptions = items(data.sources);
        const subtitleOptions = items(data.subtitles);
        const audio = audioOptions.find(option => state.manualAudio
            ? normalize(option.label) === state.manualAudio : matchesAudio(option, preference, original));
        const source = !audio && !state.manualAudio && !state.manualSource &&
            sourceOptions.find(option => matchesAudio(option, preference, original));
        const subtitleLanguage = frame.dataset.subtitleLanguage;
        const subtitle = subtitleOptions.find(option => state.manualSubtitle
            ? normalize(option.label) === state.manualSubtitle
            : option.value.toLowerCase().split('-')[0] === subtitleLanguage ||
              subtitleLanguage === 'es' && (/^spa(-|$)/i.test(option.value) || /\b(espanol|spanish)\b/.test(normalize(option.label))));
        const command = { type: 'vidrift:set' };
        const context = JSON.stringify([data.server, data.source]);

        function queue(field, choice, scope) {
            if (state.waitForClick || !choice || data[field] === choice.value) return;
            const attempt = JSON.stringify([scope, choice.value, choice.label]);
            if (state.attempts.get(field) !== attempt) {
                state.attempts.set(field, attempt);
                command[field] = choice.value;
            }
        }

        queue('audio', audio, context);
        if (!audio) queue('source', source, data.server);
        // Cambiar de fuente puede reconstruir la lista de pistas. Espera el nuevo estado.
        const external = controlsFor(frame)?.querySelector('[data-subdl-enabled]');
        if (external)
            external.checked = state.useExternal ?? (external.dataset.localSubtitles === 'true' ||
                !state.manualSubtitle && subtitleLanguage !== 'off');
        if (!command.source && !command.audio) {
            const selected = external?.checked || subtitleLanguage === 'off' && !state.manualSubtitle
                ? subtitleOptions.find(option => option.value === 'off')
                : subtitle;
            queue('subtitle', selected, JSON.stringify([context, data.audio]));
        }
        if (Object.keys(command).length > 1) send(frame, command);
        return Boolean(audio || source || state.manualSource || state.manualAudio ||
            audioOptions.length === 0 && sourceOptions.length === 0);
    }

    function controlsFor(frame) {
        return frame.closest('.inline-playback')?.querySelector('[data-vidrift-controls]');
    }

    new MutationObserver(records => {
        for (const record of records) {
            if (record.type === 'attributes' && record.target.dataset.vidrift === 'true') {
                const frame = record.target;
                const state = preferences.get(frame);
                if (state) {
                    state.attempts.delete('subtitle');
                    state.manualSubtitle = undefined;
                    state.subtitleRejected = false;
                    state.useExternal = undefined;
                }
                frame.contentWindow?.postMessage({ type: 'vidrift:get-state' }, origin);
            }
            for (const node of record.addedNodes) {
                if (!(node instanceof HTMLElement)) continue;
                const layer = node.matches('[data-subdl-cues]') ? node : node.querySelector('[data-subdl-cues]');
                const frame = layer?.parentElement.querySelector('iframe[data-vidrift="true"]');
                if (frame && controlsFor(frame)?.querySelector('[data-subdl-enabled]')?.dataset.localSubtitles === 'true') {
                    const state = preferences.get(frame);
                    if (state) state.useExternal = true;
                }
                frame?.contentWindow?.postMessage({ type: 'vidrift:get-state' }, origin);
            }
        }
    }).observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-subtitle-language'] });

    document.addEventListener('load', event => {
        const frame = event.target;
        if (!(frame instanceof HTMLIFrameElement) || frame.dataset.vidrift !== 'true') return;

        const handshake = {};
        awaiting.set(frame, handshake);
        send(frame, { type: 'vidrift:fullscreen-state', on: document.fullscreenElement === frame.parentElement });
        for (const delay of [0, 500, 1500, 4000, 8000]) {
            setTimeout(() => {
                if (frame.isConnected && awaiting.get(frame) === handshake)
                    frame.contentWindow?.postMessage({ type: 'vidrift:get-state' }, origin);
            }, delay);
        }
        setTimeout(() => {
            if (!frame.isConnected || awaiting.get(frame) !== handshake) return;
            const status = controlsFor(frame)?.querySelector('[data-vidrift-status]');
            if (status) status.textContent = 'VidRift aún no comunicó las pistas. Comprueba también el menú del vídeo.';
        }, 10000);
    }, true);

    // La página del servidor puede gastar la pulsación antes de avisar, y el navegador rechaza la pantalla completa
    // (había que pulsar varias veces): en el escritorio se le pide a StreamHub, que entra igual que con el mando.
    async function enterFullscreen(screen) {
        try { await screen.requestFullscreen(); }
        catch (error) {
            if (!window.chrome?.webview) throw error;
            window.chrome.webview.postMessage({ kind: 'streamhub-player-fullscreen' });
        }
    }

    window.addEventListener('message', event => {
        if (event.origin !== origin || !event.data || typeof event.data !== 'object') return;

        const frame = [...document.querySelectorAll('iframe[data-vidrift="true"]')]
            .find(candidate => candidate.contentWindow === event.source);
        const controls = frame && controlsFor(frame);
        if (!controls) return;

        const data = event.data;
        window.streamHubPlaybackProgress?.syncVidRift(frame, data, origin);
        updateCaptions(frame, data);
        const status = controls.querySelector('[data-vidrift-status]');
        const state = preferencesFor(frame);
        if (data.type === 'vidrift:fullscreen') {
            const screen = frame.parentElement;
            if (screen.classList.contains('player-viewport')) {
                // Ya estaba en grande por el ⛶ de StreamHub (sin pantalla completa real): el botón de dentro sale.
                screen.classList.remove('player-viewport');
                send(frame, { type: 'vidrift:fullscreen-state', on: false });
            }
            else if (data.on === true && document.fullscreenElement !== screen)
                enterFullscreen(screen).catch(() => { status.textContent = 'No se pudo abrir la pantalla completa.'; });
            else if (data.on === false && document.fullscreenElement === screen)
                document.exitFullscreen().catch(() => {});
        }
        if ((data.type === 'vidrift:unpaused' || data.type === 'vidrift:progress') && state.waitForClick) {
            state.waitForClick = false;
            state.attempts.clear();
            send(frame, { type: 'vidrift:get-state' });
        }
        if (data.type === 'vidrift:wont-play') status.textContent = 'VidRift no pudo reproducir este contenido.';
        if (data.type === 'vidrift:command-error' && Object.hasOwn(fields, data.field)) {
            if (data.reason === 'click-required') {
                state.waitForClick = true;
                status.textContent = 'Pulsa Play dentro del vídeo para que VidRift acepte los cambios de pista.';
            } else {
                status.textContent = 'VidRift rechazó la pista o versión seleccionada.';
                if (data.field === 'subtitle') state.subtitleRejected = true;
                send(frame, { type: 'vidrift:get-state' });
            }
        }
        if (data.type !== 'vidrift:state') return;
        awaiting.delete(frame);

        const hasPreferredAudio = applyPreference(frame, data);
        for (const [field, collection] of Object.entries(fields)) {
            const select = controls.querySelector(`[data-vidrift-field="${field}"]`);
            const options = items(data[collection]);
            select.parentElement.hidden = options.length === 0;
            const changed = options.length !== select.options.length || options.some((option, index) =>
                select.options[index].value !== option.value || select.options[index].text !== option.label);
            if (changed) select.replaceChildren(...options.map(option => new Option(option.label, option.value)));
            select.value = typeof data[field] === 'string' ? data[field] : '';
            if (field === 'subtitle' && !state.waitForClick && !state.subtitleRejected)
                status.textContent = !hasPreferredAudio ? 'VidRift no anuncia una pista de audio del idioma elegido para esta fuente.' :
                    frame.dataset.subtitleLanguage !== 'off' && !options.some(option => option.value !== 'off') ?
                        'VidRift todavía no anuncia subtítulos para este servidor.' : '';
        }
    });

    document.addEventListener('fullscreenchange', () => {
        for (const frame of document.querySelectorAll('iframe[data-vidrift="true"]'))
            send(frame, { type: 'vidrift:fullscreen-state', on: document.fullscreenElement === frame.parentElement });
    });

    document.addEventListener('change', event => {
        const select = event.target;
        if (select instanceof HTMLInputElement && select.hasAttribute('data-subdl-enabled')) {
            const section = select.closest('.inline-playback');
            const frame = section?.querySelector('iframe[data-vidrift="true"]');
            const text = section?.querySelector('[data-subdl-cues] span');
            if (!select.checked && text) text.textContent = '';
            if (frame) {
                const state = preferencesFor(frame);
                state.useExternal = select.checked;
                state.attempts.delete('subtitle');
                send(frame, { type: 'vidrift:get-state' });
            }
            return;
        }
        if (!(select instanceof HTMLSelectElement) || !select.closest('[data-vidrift-controls]')) return;
        const field = select.dataset.vidriftField;
        if (!Object.hasOwn(fields, field)) return;

        const frame = select.closest('.inline-playback')?.querySelector('iframe[data-vidrift="true"]');
        if (!frame) return;
        const state = preferencesFor(frame);
        state.attempts.delete(field);
        if (field === 'audio') state.manualAudio = normalize(select.selectedOptions[0].text);
        if (field === 'subtitle') {
            state.manualSubtitle = normalize(select.selectedOptions[0].text);
            state.subtitleRejected = false;
            state.useExternal = false;
            const subdl = controlsFor(frame)?.querySelector('[data-subdl-enabled]');
            if (subdl) subdl.checked = false;
        }
        if (field === 'source' || field === 'server') {
            state.manualSource = field === 'source';
            state.subtitleRejected = false;
            state.attempts.clear();
        }
        send(frame, { type: 'vidrift:set', [field]: select.value });
    });
})();
