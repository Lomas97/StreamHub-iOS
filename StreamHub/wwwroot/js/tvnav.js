(function () {
    const hybrid = !!document.querySelector('meta[name="streamhub-hybrid"]');
    const sel = '[data-nav]';
    const visible = el => el.offsetParent !== null && !el.disabled &&
        !el.closest('details:not([open]) > :not(summary), [hidden], [inert]');
    const scope = () => document.querySelector('dialog[open]') || document;

    function center(el) {
        const r = el.getBoundingClientRect();
        return { x: r.left + r.width / 2, y: r.top + r.height / 2, r };
    }

    function move(dir) {
        const all = Array.from(scope().querySelectorAll(sel)).filter(visible);
        const cur = all.includes(document.activeElement) ? document.activeElement : null;
        if (!all.length) return;
        if (!cur) { all[0].focus(); return; }
        const c = center(cur);
        let best = null, bestScore = Infinity;
        for (const el of all) {
            if (el === cur) continue;
            const p = center(el);
            const dx = p.x - c.x, dy = p.y - c.y;
            let main, cross;
            if (dir === 'ArrowRight') { main = dx; cross = Math.abs(dy); }
            else if (dir === 'ArrowLeft') { main = -dx; cross = Math.abs(dy); }
            else if (dir === 'ArrowDown') { main = dy; cross = Math.abs(dx); }
            else { main = -dy; cross = Math.abs(dx); }
            if (main <= 1) continue;
            const score = main + cross * 3;
            if (score < bestScore) { bestScore = score; best = el; }
        }
        if (best) best.focus();
    }

    document.addEventListener('keydown', e => {
        if (hybrid) return;
        const tag = (e.target.tagName || '').toLowerCase();
        const typing = tag === 'textarea' || tag === 'select' ||
            tag === 'input';
        if (e.key.startsWith('Arrow')) {
            const horizontal = e.key === 'ArrowLeft' || e.key === 'ArrowRight';
            if (tag === 'select' || typing && horizontal) return;
            e.preventDefault();
            move(e.key);
        } else if (e.key === 'Escape' || e.key === 'BrowserBack') {
            if (e.target.closest?.('dialog[open]')) return;
            if (typing) { e.target.blur(); return; }
            history.back();
        }
    });

    document.addEventListener('focusin', e => {
        if (hybrid) return;
        const el = e.target;
        if (el.matches && el.matches(sel) && !el.closest('[data-carousel-track], [data-big-picture] .topbar')) {
            el.scrollIntoView({ block: 'nearest', inline: 'center', behavior: 'smooth' });
        }
    });

    window.streamhub = {
        hasInlineDesktopPlayer: () => window.streamHubInlineDesktopPlayer === true,
        isDesktopHost: () => !!window.chrome?.webview && (window.streamHubDesktopPopupGuard === true ||
            document.documentElement.hasAttribute("data-streamhub-desktop")),
        focusFirst: () => {
            const el = Array.from(document.querySelectorAll('main ' + sel)).find(visible);
            if (el) el.focus();
        },
        downloadList: text => {
            const url = URL.createObjectURL(new Blob([text], { type: 'application/json' }));
            const link = document.createElement('a');
            link.href = url;
            link.download = 'streamhub-lista.json';
            link.click();
            setTimeout(() => URL.revokeObjectURL(url), 1000);
        },
        copyLink: url => navigator.clipboard.writeText(url),
        setTvMode: active => { document.documentElement.toggleAttribute('data-tv-mode', active); },
        setTheme: key => { document.documentElement.setAttribute('data-theme', key || 'streamhub'); }
    };
})();

document.addEventListener('keydown', event => {
    if (document.querySelector('meta[name="streamhub-hybrid"]')) return;
    if (event.key.toLowerCase() !== 'k' || !(event.ctrlKey || event.metaKey) || event.altKey) return;
    const search = document.querySelector('.header-search input');
    if (!search) return;
    event.preventDefault();
    search.focus();
    search.select();
});
