export function watchCatalogEnd(tail, receiver, waitForScroll) {
    const margin = 300;
    const listeners = new AbortController();
    let observer;
    function stop() {
        observer?.disconnect();
        listeners.abort();
    }
    function load() {
        if (!tail.isConnected || listeners.signal.aborted) return;
        stop();
        void receiver.invokeMethodAsync('OnCatalogEndAsync').catch(() => {});
    }
    function nearEnd() {
        const top = tail.getBoundingClientRect().top;
        if (top >= 0 && top <= innerHeight + margin) load();
    }
    if (!waitForScroll && 'IntersectionObserver' in window) {
        observer = new IntersectionObserver(entries => {
            if (entries.some(entry => entry.isIntersecting)) load();
        }, { rootMargin: `0px 0px ${margin}px 0px` });
        observer.observe(tail);
    } else {
        const options = { passive: true, signal: listeners.signal };
        window.addEventListener('scroll', nearEnd, options);
        window.addEventListener('wheel', nearEnd, options);
        window.addEventListener('touchmove', nearEnd, options);
        window.addEventListener('keydown', event => {
            if (!event.target.matches?.('input, textarea, select, [contenteditable]') &&
                ['ArrowDown', 'PageDown', 'End', ' '].includes(event.key)) nearEnd();
        }, options);
    }
    return { stop };
}
