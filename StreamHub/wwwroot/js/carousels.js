(() => {
    const trackSelector = '[data-carousel-track]';
    let scheduled = false;
    let gesture, cancelClick, coastingTrack, inertia = 0;
    const reduced = () => matchMedia('(prefers-reduced-motion: reduce)').matches || document.documentElement.hasAttribute('data-bp-reduced-motion');

    function stopMotion() {
        cancelAnimationFrame(inertia);
        inertia = 0;
        coastingTrack?.classList.remove('is-coasting');
        coastingTrack = null;
    }

    function glide(track, speed) {
        if (reduced() || Math.abs(speed) < .05) return;
        coastingTrack = track;
        track.classList.add('is-coasting');
        let previous = performance.now();
        const tick = now => {
            if (!track.isConnected) { stopMotion(); return; }
            const delta = Math.min(32, now - previous);
            previous = now;
            const before = track.scrollLeft;
            track.scrollLeft += speed * delta;
            speed *= Math.pow(.92, delta / 16);
            if (Math.abs(speed) > .035 && Math.abs(track.scrollLeft - before) >= .25)
                inertia = requestAnimationFrame(tick);
            else stopMotion();
        };
        inertia = requestAnimationFrame(tick);
    }

    document.addEventListener('pointerdown', event => {
        const track = event.target.closest?.(trackSelector);
        if (!track || event.pointerType !== 'mouse' || event.button !== 0 ||
            event.target.closest('button,input,select,textarea,[contenteditable]') ||
            track.scrollWidth <= track.clientWidth + 2) return;
        stopMotion();
        cancelClick = null;
        gesture = { track, id: event.pointerId, x: event.clientX, y: event.clientY,
            scroll: track.scrollLeft, last: event.clientX, time: performance.now(), speed: 0, dragged: false };
    });

    document.addEventListener('pointermove', event => {
        if (!gesture || gesture.id !== event.pointerId) return;
        const { track } = gesture;
        if (!track.isConnected || !(event.buttons & 1)) { finish(event, false); return; }
        if (!gesture.dragged) {
            const dx = Math.abs(event.clientX - gesture.x);
            const dy = Math.abs(event.clientY - gesture.y);
            if (dy >= 8 && dy > dx) { gesture = null; return; }
            if (dx < 7) return;
            gesture.dragged = true;
            track.classList.add('is-dragging');
            track.setPointerCapture(event.pointerId);
            window.getSelection()?.removeAllRanges();
        }
        event.preventDefault();
        const now = performance.now();
        const speed = (gesture.last - event.clientX) / Math.max(8, now - gesture.time);
        gesture.speed = Math.max(-3, Math.min(3, speed));
        gesture.last = event.clientX;
        gesture.time = now;
        track.scrollLeft = gesture.scroll + gesture.x - event.clientX;
    }, { passive: false });

    function finish(event, coast) {
        if (!gesture || gesture.id !== event.pointerId) return;
        const { track, id, dragged, speed, time } = gesture;
        gesture = null;
        if (!dragged) return;
        track.classList.remove('is-dragging');
        if (track.hasPointerCapture(id)) track.releasePointerCapture(id);
        cancelClick = track;
        setTimeout(() => { if (cancelClick === track) cancelClick = null; }, 0);
        if (coast && performance.now() - time < 100) glide(track, speed);
    }
    document.addEventListener('pointerup', event => finish(event, true));
    document.addEventListener('pointercancel', event => finish(event, false));
    document.addEventListener('lostpointercapture', event => finish(event, false));
    document.addEventListener('dragstart', event => {
        if (event.target.closest?.(trackSelector)) event.preventDefault();
    });
    document.addEventListener('click', event => {
        if (cancelClick && event.target.closest?.(trackSelector) === cancelClick && event.detail !== 0) {
            event.preventDefault();
            event.stopImmediatePropagation();
            cancelClick = null;
        }
    }, true);

    document.addEventListener('wheel', event => {
        const track = event.target.closest?.(trackSelector);
        if (!track || !event.shiftKey || Math.abs(event.deltaX) > Math.abs(event.deltaY) || !event.deltaY) return;
        if (track.scrollWidth <= track.clientWidth + 2) return;
        event.preventDefault();
        stopMotion();
        track.scrollLeft += event.deltaY * (event.deltaMode === 1 ? 16 : event.deltaMode === 2 ? track.clientWidth : 1);
    }, { passive: false });

    document.addEventListener('focusin', event => {
        const track = event.target.closest?.(trackSelector);
        if (!track || !event.target.matches('[data-nav]')) return;
        stopMotion();
        const element = event.target.getBoundingClientRect();
        const bounds = track.getBoundingClientRect();
        const offset = element.left < bounds.left ? element.left - bounds.left :
            element.right > bounds.right ? element.right - bounds.right : 0;
        if (offset) track.scrollBy({ left: offset, behavior: reduced() ? 'instant' : 'smooth' });
    });

    function update(track) {
        const carousel = track.closest('[data-carousel]');
        const first = carousel?.querySelector('[data-carousel-step="-1"]');
        const last = carousel?.querySelector('[data-carousel-step="1"]');
        if (!first || !last) return;
        const maximum = track.scrollWidth - track.clientWidth;
        first.disabled = track.scrollLeft <= 2;
        last.disabled = track.scrollLeft >= maximum - 2;
    }

    function scheduleUpdate() {
        if (scheduled) return;
        scheduled = true;
        requestAnimationFrame(() => {
            scheduled = false;
            document.querySelectorAll(trackSelector).forEach(update);
        });
    }

    document.addEventListener('click', event => {
        const button = event.target.closest?.('[data-carousel-step]');
        const track = button?.closest('[data-carousel]')?.querySelector(trackSelector);
        if (!track || button.disabled) return;
        const step = Number(button.dataset.carouselStep);
        stopMotion();
        const behaviour = reduced() ? 'instant' : 'smooth';
        track.scrollBy({ left: step * Math.max(1, track.clientWidth * .83), behavior: behaviour });
    });

    document.addEventListener('scroll', event => {
        if (event.target.matches?.(trackSelector)) update(event.target);
    }, true);
    const saved = new Map();
    let pendingRestore;
    document.addEventListener('click', event => {
        if (event.defaultPrevented || event.ctrlKey || event.shiftKey || event.metaKey || event.altKey) return;
        const link = event.target.closest?.('a[href]');
        const track = link?.closest(trackSelector);
        if (!track || link.origin !== location.origin) return;
        const row = Array.from(document.querySelectorAll(trackSelector)).indexOf(track);
        if (saved.size >= 30) saved.delete(saved.keys().next().value);
        saved.set(location.href, { row, href: link.href, left: track.scrollLeft });
    });
    function restore() {
        const state = pendingRestore;
        if (!state || state.page !== location.href || performance.now() > state.until) {
            pendingRestore = null;
            return;
        }
        const tracks = [...document.querySelectorAll(trackSelector)];
        const linkIn = track => Array.from(track?.querySelectorAll('a[href]') || []).find(link => link.href === state.href);
        const track = tracks[state.row];
        const found = linkIn(track) || tracks.map(linkIn).find(Boolean);
        if (!found) return;
        pendingRestore = null;
        found.closest(trackSelector).scrollTo({ left: state.left, behavior: 'instant' });
        found.focus({ preventScroll: true });
    }
    window.addEventListener('popstate', () => {
        const state = saved.get(location.href);
        pendingRestore = state ? { ...state, page: location.href, until: performance.now() + 5000 } : null;
        requestAnimationFrame(restore);
    });
    window.addEventListener('resize', scheduleUpdate);
    new MutationObserver(() => { scheduleUpdate(); if (pendingRestore) requestAnimationFrame(restore); }).observe(document.body, { childList: true, subtree: true });
    scheduleUpdate();
})();
