document.addEventListener('click', event => {
    const button = event.target.closest?.('[data-player-fullscreen]');
    const screen = button?.closest('.inline-playback')?.querySelector('.inline-playback-screen');
    if (screen) void toggleFullscreen(screen, button);
});

let fullscreenButton;
let controlsScreen;
let hideControls;

function clearFullscreenControls() {
    window.clearTimeout(hideControls);
    controlsScreen?.classList.remove('player-controls-visible');
    controlsScreen = undefined;
}

document.addEventListener('pointermove', event => {
    if (event.pointerType !== 'mouse') return;
    const screen = event.target.closest?.('.inline-playback-screen');
    if (!screen || (document.fullscreenElement !== screen && !screen.classList.contains('player-viewport'))) return;
    clearFullscreenControls();
    controlsScreen = screen;
    screen.classList.add('player-controls-visible');
    hideControls = window.setTimeout(clearFullscreenControls, 2200);
}, { passive: true });

async function toggleFullscreen(screen, button) {
    if (document.fullscreenElement === screen) {
        await document.exitFullscreen();
        return;
    }
    if (screen.classList.contains('player-viewport')) {
        clearFullscreenControls();
        screen.classList.remove('player-viewport');
        button?.focus({ preventScroll: true });
        return;
    }
    fullscreenButton = button;
    try {
        await screen.requestFullscreen();
    } catch {
        if (!document.documentElement.hasAttribute('data-big-picture')) {
            if (button) button.textContent = 'Pantalla completa no disponible';
            return;
        }
        screen.classList.add('player-viewport');
    }

}

document.addEventListener('click', event => {
    const exit = event.target.closest?.('[data-player-exit]');
    if (exit) void toggleFullscreen(exit.closest('.inline-playback-screen'), fullscreenButton);
});

document.addEventListener('fullscreenchange', () => {
    if (!document.fullscreenElement) {
        clearFullscreenControls();
        fullscreenButton?.focus({ preventScroll: true });
    }
});

document.addEventListener('keydown', event => {
    if (event.key !== 'Escape') return;
    const screen = document.querySelector('.player-viewport, .inline-playback-screen:fullscreen');
    if (!screen) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    void toggleFullscreen(screen, fullscreenButton);
}, { capture: true });
