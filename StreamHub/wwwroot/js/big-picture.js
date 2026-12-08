(() => {
    const bridge = window.chrome?.webview;
    if (!bridge || window.top !== window || !['http://localhost:5000', 'http://localhost:5001'].includes(location.origin)) return;

    const root = document.documentElement;
    let settings;
    let menu;
    let clock;
    let toggle;
    let systemBar;
    let observedHeader;
    const headerResize = new ResizeObserver(() => {
        if (observedHeader) root.style.setProperty('--bp-header-height', observedHeader.offsetHeight + 'px');
    });
    let previousFocus;
    let frame = 0;
    let held = '';
    let nextRepeat = 0;
    let buttons = [];
    let lastPlaying;
    const send = command => bridge.postMessage({ kind: 'streamhub-system', command });
    const items = [
        ['Inicio', '/'], ['Cambiar de perfil', '/perfiles'], ['Ajustes de StreamHub', '/ajustes'],
        ['PC principal', '/ajustes/servidor'],
        ['Tama\u00f1o de interfaz', 'scale'], ['Animaciones reducidas', 'motion'],
        ['Monitor de salida', 'monitor'], ['Impedir suspensi\u00f3n al reproducir', 'awake'], ['Ocultar cursor con mando', 'cursor'], ['Iniciar con Windows', 'autostart'],
        ['Cerrar el servidor al salir', 'server'], ['Reiniciar StreamHub', 'restart'],
        ['Salir de Big Picture', 'windowed'], ['Cerrar StreamHub', 'close'],
        ['Suspender equipo', 'sleep'], ['Reiniciar equipo', 'reboot'], ['Apagar equipo', 'poweroff']
    ];

    function addInterface() {
        toggle = document.createElement('button');
        toggle.type = 'button';
        toggle.className = 'bp-system-toggle';
        toggle.setAttribute('data-nav', '');
        toggle.setAttribute('aria-haspopup', 'dialog');
        toggle.textContent = 'Sistema';
        toggle.addEventListener('click', openMenu);
        clock = document.createElement('time');
        clock.className = 'bp-clock';

        menu = document.createElement('dialog');
        menu.className = 'bp-system';
        menu.setAttribute('aria-labelledby', 'bp-system-title');
        const heading = document.createElement('h2');
        heading.id = 'bp-system-title';
        heading.textContent = 'Big Picture';
        const grid = document.createElement('div');
        grid.className = 'bp-system-actions';
        for (const [label, action] of items) {
            const button = document.createElement('button');
            button.type = 'button';
            button.className = 'btn-tv';
            button.setAttribute('data-nav', '');
            button.dataset.action = action;
            button.textContent = label;
            button.addEventListener('click', () => {
                if (action.startsWith('/')) {
                    menu.close();
                    if (action === '/ajustes/servidor' || !window.Blazor?.navigateTo) location.assign(action);
                    else window.Blazor.navigateTo(action);
                } else {
                    if (['windowed', 'close', 'restart'].includes(action)) menu.close();
                    send(action);
                }
            });
            grid.append(button);
        }
        const close = document.createElement('button');
        close.type = 'button';
        close.className = 'btn-tv bp-system-close';
        close.setAttribute('data-nav', '');
        close.textContent = 'Volver';
        close.addEventListener('click', () => menu.close());
        menu.append(heading, grid, close);
        menu.addEventListener('close', () => previousFocus?.isConnected && previousFocus.focus({ preventScroll: true }));
        systemBar = document.createElement('div');
        systemBar.className = 'bp-system-bar';
        systemBar.append(clock, toggle);
        document.body.append(menu);
        placeSystemBar();
    }

    function placeSystemBar() {
        if (!systemBar) return;
        const header = document.querySelector('.shell > .topbar');
        if (header !== observedHeader) {
            headerResize.disconnect();
            observedHeader = header;
            if (header) headerResize.observe(header);
            else root.style.removeProperty('--bp-header-height');
        }
        if (header && systemBar.parentElement !== header) header.append(systemBar);
        if (!header && systemBar.parentElement !== document.body) document.body.prepend(systemBar);
    }

    function openMenu() {
        if (!settings?.active || menu.open) return;
        previousFocus = document.activeElement;
        menu.showModal();
    }

    function updateClock() {
        if (clock) clock.textContent = new Intl.DateTimeFormat('es-ES', { timeStyle: 'short' }).format();
    }

    function apply(value) {
        if (settings?.KeepAwake !== value.KeepAwake) lastPlaying = undefined;
        settings = value;
        root.toggleAttribute('data-big-picture', value.active);
        root.toggleAttribute('data-bp-reduced-motion', value.ReduceMotion);
        root.dataset.bpScale = value.Scale;
        if (!value.active) {
            menu?.close();
            if (frame) cancelAnimationFrame(frame);
            frame = 0;
            return;
        }
        if (!menu) addInterface();
        updateClock();
        const state = { scale: value.Scale === 'large' ? 'Grande' : value.Scale === 'compact' ? 'Compacto' : 'Normal',
            motion: value.ReduceMotion, cursor: value.HideCursor, autostart: value.autoStart, server: value.StopServer, awake: value.KeepAwake, monitor: value.monitor || 'Predeterminado' };
        for (const [label, action] of items) {
            if (!Object.hasOwn(state, action)) continue;
            const current = typeof state[action] === 'boolean' ? (state[action] ? 'S\u00ed' : 'No') : state[action];
            menu.querySelector('[data-action="' + action + '"]').textContent = label + ' \u00b7 ' + current;
        }
        updatePlayback();
        if (!frame) frame = requestAnimationFrame(poll);
    }

    function back() {
        if (menu?.open) { menu.close(); return; }
        if (document.fullscreenElement) { document.exitFullscreen().catch(() => {}); return; }
        if (location.pathname !== '/') history.back();
    }

    function poll(now) {
        const pad = navigator.getGamepads?.().find(value => value?.connected);
        if (pad) {
            const down = index => pad.buttons[index]?.pressed;
            const pressed = [0, 1, 9, 4, 5].map(down);
            const x = pad.axes[0] || 0, y = pad.axes[1] || 0;
            const direction = down(12) || y < -.6 ? 'ArrowUp' : down(13) || y > .6 ? 'ArrowDown' :
                down(14) || x < -.6 ? 'ArrowLeft' : down(15) || x > .6 ? 'ArrowRight' : '';
            if (direction || pressed.some(Boolean)) root.toggleAttribute('data-bp-cursor-hidden', settings.HideCursor);
            if (direction && (direction !== held || now >= nextRepeat)) {
                document.activeElement.dispatchEvent(new KeyboardEvent('keydown', { key: direction, bubbles: true, cancelable: true }));
                nextRepeat = now + (direction === held ? 110 : 300);
            }
            if (pressed[0] && !buttons[0]) {
                const active = document.activeElement;
                if (active === document.body) window.streamhub.focusFirst();
                else if (active.matches('video, .inline-playback')) toggleVideo(active);
                else if (active.matches('select')) {
                    try { active.showPicker(); } catch { active.focus(); }
                }
                else if (active.matches('input:not([type=button]), textarea')) active.focus();
                else active.click();
            }
            if (pressed[1] && !buttons[1]) back();
            if (pressed[2] && !buttons[2]) { if (menu.open) menu.close(); else openMenu(); }
            if (!menu.open && !document.fullscreenElement) {
                if (pressed[3] && !buttons[3]) stepSection(-1);
                if (pressed[4] && !buttons[4]) stepSection(1);
            }
            buttons = pressed;
            held = direction;
        } else {
            buttons = [];
            held = '';
        }
        frame = requestAnimationFrame(poll);
    }

    function toggleVideo(target) {
        const video = target.matches('video') ? target : target.querySelector('video');
        if (!video) return;
        if (video.paused) video.play().catch(() => {});
        else video.pause();
    }

    function stepSection(direction) {
        const links = [...document.querySelectorAll('.topbar-links a')];
        const active = links.indexOf(document.activeElement);
        if (!links.length) return;
        links[active < 0 ? (direction > 0 ? 0 : links.length - 1) :
            (active + direction + links.length) % links.length].focus();
    }
    function updatePlayback() {
        if (!settings?.active || !settings.KeepAwake) return;
        const playing = !document.hidden && Array.from(document.querySelectorAll('video'))
            .some(video => !video.paused && !video.ended);
        if (lastPlaying === playing) return;
        lastPlaying = playing;
        send(playing ? 'playing' : 'paused');
    }
    for (const type of ['playing', 'pause', 'ended', 'emptied', 'visibilitychange'])
        document.addEventListener(type, updatePlayback, true);

    new MutationObserver(() => {
        placeSystemBar();
        updatePlayback();
    }).observe(document.body, { childList: true, subtree: true });

    document.addEventListener('focusin', event => {
        if (!settings?.active) return;
        const src = event.target.closest?.('.media-card')?.querySelector('img')?.src;
        const url = src && new URL(src);
        if (url?.origin === 'https://image.tmdb.org')
            root.style.setProperty('--bp-backdrop', 'url("' + url.href + '")');
        else root.style.removeProperty('--bp-backdrop');
    });
    bridge.addEventListener('message', event => {
        if (event.data?.kind === 'streamhub-desktop-settings') apply(event.data);
    });
    document.addEventListener('pointermove', () => root.removeAttribute('data-bp-cursor-hidden'), { passive: true });
    document.addEventListener('keydown', event => {
        if (!settings?.active) return;
        if (event.code === 'MediaPlayPause' || (event.code === 'Space' && event.target.matches('video, .inline-playback'))) {
            event.preventDefault();
            toggleVideo(event.target.closest('.inline-playback') || document.querySelector('.inline-playback') || document.body);
            return;
        }
        if (event.key !== 'F10') return;
        event.preventDefault();
        if (menu.open) menu.close();
        else openMenu();
    });
    setInterval(updateClock, 15000);
})();
