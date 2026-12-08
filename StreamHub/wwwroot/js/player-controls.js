(() => {
    window.streamHubSaveSubtitle = async (name, url) => {
        const prefix = 'data:text/vtt;charset=utf-8;base64,';
        if (!url.startsWith(prefix)) throw new Error('Formato de subtítulos incorrecto.');
        if (window.streamHubDesktopSaveSubtitle) {
            await window.streamHubDesktopSaveSubtitle(name, url.slice(prefix.length));
            return true;
        }
        const download = document.createElement('a');
        download.href = url;
        download.download = name;
        download.click();
        return false;
    };
    const origin = 'https://embed.vidrift.net';
    const selector = '.inline-playback-screen > video';
    const settings = new WeakSet();
    const key = (section, field) => `streamhub.player.${section.dataset.playbackProfile}.${field}`;

    function preference(section, field, fallback) {
        try {
            const stored = localStorage.getItem(key(section, field));
            return stored === null ? fallback : Number(stored);
        } catch { return fallback; }
    }

    function remember(section, field, value) {
        try { localStorage.setItem(key(section, field), String(value)); }
        catch { /* Browser storage may be unavailable. */ }
    }

    function player(section) {
        return section.querySelector(selector) ?? section.querySelector('iframe[data-vidrift="true"]');
    }

    function command(media, action, value) {
        if (!media) return;
        if (media instanceof HTMLIFrameElement) {
            const message = action === 'back' || action === 'forward'
                ? { type: 'vidrift:skip', seconds: action === 'back' ? -10 : 10 }
                : action === 'speed' ? { type: 'vidrift:set', speed: value } : null;
            if (message) media.contentWindow?.postMessage(message, origin);
            return;
        }
        if (action === 'back' || action === 'forward') {
            if (Number.isFinite(media.duration))
                media.currentTime = Math.max(0, Math.min(media.duration, media.currentTime + (action === 'back' ? -10 : 10)));
        } else if (action === 'speed') media.playbackRate = value;
        else if (action === 'toggle') {
            if (media.paused) void media.play().catch(() => {});
            else media.pause();
        } else if (action === 'pip') {
            if (document.pictureInPictureElement === media) void document.exitPictureInPicture().catch(() => {});
            else void media.requestPictureInPicture?.().catch(() => {});
        } else if (action === 'volume') media.volume = Math.max(0, Math.min(1, media.volume + value));
    }

    document.addEventListener('click', event => {
        const button = event.target.closest?.('[data-player-command]');
        const section = button?.closest('[data-playback-profile]');
        if (section) command(player(section), button.dataset.playerCommand);
    });

    document.addEventListener('change', event => {
        const option = event.target;
        if (!option.matches?.('[data-player-speed]')) return;
        const section = option.closest('[data-playback-profile]');
        const speed = Number(option.value);
        if (!section || ![.75, 1, 1.25, 1.5, 2].includes(speed)) return;
        command(player(section), 'speed', speed);
        remember(section, 'rate', speed);
    });

    document.addEventListener('loadedmetadata', event => {
        const video = event.target;
        if (!(video instanceof HTMLVideoElement) || !video.matches(selector) || settings.has(video)) return;
        const section = video.closest('[data-playback-profile]');
        if (!section) return;
        settings.add(video);
        const rate = preference(section, 'rate', 1);
        const volume = preference(section, 'volume', 1);
        if ([.75, 1, 1.25, 1.5, 2].includes(rate)) {
            video.playbackRate = rate;
            const speed = section.querySelector('[data-player-speed]');
            if (speed) speed.value = String(rate);
        }
        if (Number.isFinite(volume)) video.volume = Math.max(0, Math.min(1, volume));
        const pip = section.querySelector('[data-player-command="pip"]');
        if (pip && document.pictureInPictureEnabled && video.requestPictureInPicture) pip.hidden = false;
        video.addEventListener('volumechange', () => remember(section, 'volume', video.volume));
    }, true);

    document.addEventListener('timeupdate', event => {
        const video = event.target;
        if (!(video instanceof HTMLVideoElement) || !video.matches(selector)) return;
        const section = video.closest('[data-playback-profile]');
        for (const button of section?.querySelectorAll('[data-player-segment]') ?? []) {
            const start = Number(button.dataset.playerStart), end = Number(button.dataset.playerEnd);
            button.hidden = !(video.currentTime >= start && video.currentTime < end && end <= video.duration);
        }
    }, true);

    document.addEventListener('click', event => {
        const button = event.target.closest?.('[data-player-segment]');
        const video = button?.closest('[data-playback-profile]')?.querySelector(selector);
        const end = Number(button?.dataset.playerEnd);
        if (video && Number.isFinite(end) && end > video.currentTime && end <= video.duration)
            video.currentTime = end;
    });

    document.addEventListener('streamhub:hls-levels', event => {
        const video = event.target;
        if (!video.matches?.(selector)) return;
        const section = video.closest('[data-playback-profile]');
        const menu = section?.querySelector('[data-player-quality]');
        if (!menu) return;
        const levels = event.detail.filter(level => level.height > 0);
        menu.replaceChildren(new Option('Automática', '-1'), ...levels.map(level => new Option(
            level.height + 'p' + (level.bitrate > 0 ? ' · ' + (level.bitrate / 1e6).toFixed(1) + ' Mbps' : ''), level.index)));
        menu.closest('[data-player-quality-label]').hidden = levels.length < 2;
        const preferred = preference(section, 'height', 0);
        const level = levels.find(item => item.height === preferred);
        if (level) {
            menu.value = String(level.index);
            video.dispatchEvent(new CustomEvent('streamhub:hls-select', { bubbles: true, detail: level.index }));
        }
        levels.forEach(item => {
            const option = Array.from(menu.options).find(candidate => candidate.value === String(item.index));
            if (option) option.dataset.height = item.height;
        });
    });

    document.addEventListener('change', event => {
        const menu = event.target;
        if (!menu.matches?.('[data-player-quality]')) return;
        const section = menu.closest('[data-playback-profile]');
        const video = section?.querySelector(selector);
        if (!video) return;
        remember(section, 'height', Number(menu.selectedOptions[0]?.dataset.height) || 0);
        video.dispatchEvent(new CustomEvent('streamhub:hls-select', { bubbles: true, detail: Number(menu.value) }));
    });

    function updateNativeStatus(event) {
        const video = event.target;
        if (!(video instanceof HTMLVideoElement) || !video.matches(selector)) return;
        const section = video.closest('[data-playback-profile]');
        const status = section?.querySelector('[data-player-buffering]');
        const details = section?.querySelector('[data-player-technical]');
        const waiting = ['waiting', 'stalled'].includes(event.type);
        if (status && (waiting || ['playing', 'pause', 'error'].includes(event.type))) {
            status.hidden = !waiting || video.paused;
            status.textContent = waiting ? 'El reproductor está esperando datos de la fuente…' : '';
        }
        if (details && ['loadedmetadata', 'resize'].includes(event.type)) {
            const format = video.dataset.hlsUrl ? 'HLS' : null;
            const size = video.videoWidth > 0 && video.videoHeight > 0 ? video.videoWidth + ' · ' + video.videoHeight : null;
            details.textContent = [format, size].filter(Boolean).join(' · ');
        }
        if (event.type !== 'playing' || !('mediaSession' in navigator)) return;
        const title = section?.dataset.playbackTitle;
        if (title && typeof MediaMetadata !== 'undefined') navigator.mediaSession.metadata = new MediaMetadata({ title });
        const actions = {
            play: () => { if (video.isConnected) void video.play().catch(() => {}); },
            pause: () => { if (video.isConnected) video.pause(); },
            seekbackward: () => { if (video.isConnected) command(video, 'back'); },
            seekforward: () => { if (video.isConnected) command(video, 'forward'); }
        };
        for (const [name, handler] of Object.entries(actions)) {
            try { navigator.mediaSession.setActionHandler(name, handler); } catch { /* Unsupported action. */ }
        }
    }

    for (const type of ['waiting', 'stalled', 'playing', 'pause', 'error', 'loadedmetadata', 'resize'])
        document.addEventListener(type, updateNativeStatus, true);

    document.addEventListener('keydown', event => {
        if (event.defaultPrevented || event.ctrlKey || event.altKey || event.metaKey || event.repeat ||
            event.target.closest?.('input, select, textarea, button, a, [contenteditable]')) return;
        const section = event.target.closest?.('[data-playback-profile]');
        const video = section?.querySelector(selector);
        if (!video) return;
        const action = { k: 'toggle', j: 'back', l: 'forward', '+': 'volume', '-': 'volume', f: 'fullscreen' }[event.key.toLowerCase()];
        if (!action) return;
        event.preventDefault();
        if (action === 'fullscreen') section.querySelector('[data-player-fullscreen]')?.click();
        else command(video, action, event.key === '+' ? .05 : -.05);
    });
})();
