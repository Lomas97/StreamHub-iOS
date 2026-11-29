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

    const timers = new WeakMap();
    function reveal(frame) {
        frame.removeAttribute('data-controls-hidden');
        clearTimeout(timers.get(frame));
        const video = frame.querySelector('video');
        if (video && !video.paused) timers.set(frame, setTimeout(() =>
            frame.toggleAttribute('data-controls-hidden', !video.paused), 2800));
    }
    function checkIntro(video) {
        const button = video.closest('.m-video')?.querySelector('[data-m-skip]');
        if (!button) return;
        const start = Number(button.dataset.mStart);
        const end = Number(button.dataset.mEnd);
        button.hidden = !(end > start && video.currentTime >= start && video.currentTime < end && end <= video.duration);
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

    window.streamHubMobile = { scrollTop: () => window.scrollTo(0, 0) };
})();
