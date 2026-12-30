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
        // En televisores, al entrar en otra tarjeta se aterriza en su enlace, no en sus botones rápidos.
        const tv = document.documentElement.hasAttribute('data-tv-platform');
        const card = cur.closest('.media-card');
        for (const el of all) {
            if (el === cur) continue;
            if (tv && !el.matches('.media-card-link') && el.closest('.media-card') &&
                el.closest('.media-card') !== card) continue;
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

    document.addEventListener('click', event => {
        if (hybrid || !event.isTrusted || !window.streamhub?.isDesktopHost()) return;
        const link = event.target.closest?.('a[data-platform-ranking]');
        if (!link) return;
        event.preventDefault();
        window.chrome.webview.postMessage({ kind: 'streamhub-platform-ranking', url: link.href });
    });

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
        if (el.matches && el.matches(sel) && !el.closest('[data-carousel-track], .header-search, [data-big-picture] .topbar')) {
            el.scrollIntoView({ block: 'nearest', inline: 'center', behavior: 'smooth' });
        }
    });

    window.streamhub = {
        hasHDFullViewer: () => window.streamHubHDFullViewer === true,
        hasInlineDesktopPlayer: () => window.streamHubInlineDesktopPlayer === true,
        // Televisor vinculado (Samsung, Hisense…): las páginas de reproductor van en un marco con sandbox.
        isTvHost: () => document.documentElement.hasAttribute('data-tv-platform'),
        isDesktopHost: () => !!window.chrome?.webview && (window.streamHubDesktopPopupGuard === true ||
            document.documentElement.hasAttribute("data-streamhub-desktop")),
        move,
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
        // «Parecidas»: baja hasta el carrusel en cuanto aparece (la información se carga al abrirla).
        revealSimilar: () => {
            const started = Date.now();
            const look = () => {
                const target = document.getElementById('parecidas');
                const ready = target && (target.querySelector('[data-carousel]') || target.querySelector('[role="status"]')?.textContent.indexOf('No hay') === 0);
                if (target && (ready || Date.now() - started > 4000)) target.scrollIntoView({ behavior: 'smooth', block: 'start' });
                else if (Date.now() - started < 8000) setTimeout(look, 150);
            };
            look();
        },
        // Pop y Vidrio: «Parecidas» / «Colección por estreno» se ven bajo la descripción de la ficha.
        revealShelf: () => {
            const target = document.getElementById('hero-shelf');
            if (!target) return;
            const box = target.getBoundingClientRect();
            if (box.top < 0 || box.bottom > innerHeight) target.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
        },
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
    search.focus({ preventScroll: true });
    search.select();
});

// WebView2CompositionControl may reject OS drag/drop. Keep this gesture inside the document.
document.addEventListener('pointerdown', event => {
    const row = event.target.closest?.('[data-provider-order] > .provider-order');
    if (!row || event.button !== 0 || !event.isPrimary ||
        event.target.closest('button,input,label,a') ||
        (event.pointerType === 'touch' && !event.target.closest('.provider-grip'))) return;
    event.preventDefault();
    const list = row.parentElement;
    const field = list.previousElementSibling;
    if (!field?.matches('[data-order-change]')) return;
    const id = event.pointerId;
    list.setPointerCapture(id);
    let y = event.clientY, target, tick;
    const select = () => {
        const rows = [...list.children];
        const next = rows.find(item => item.getBoundingClientRect().bottom >= y) ?? rows.at(-1);
        if (next === target) return;
        target?.classList.remove('drop-target');
        target = next;
        target?.classList.add('drop-target');
    };
    const scroll = () => {
        if (!list.isConnected || !list.hasPointerCapture(id)) return finish();
        const top = Math.max(0, document.querySelector('.topbar')?.getBoundingClientRect().bottom || 0);
        const speed = y < top + 44 ? -15 : y > innerHeight - 55 ? 15 : 0;
        if (speed) { window.scrollBy(0, speed); select(); }
        tick = requestAnimationFrame(scroll);
    };
    const listeners = new AbortController();
    const options = {signal: listeners.signal};
    function finish(e) {
        if (e?.pointerId != null && e.pointerId !== id) return;
        listeners.abort();
        cancelAnimationFrame(tick);
        row.classList.remove('dragging');
        target?.classList.remove('drop-target');
        if (list.hasPointerCapture(id)) list.releasePointerCapture(id);
        if (e?.type !== 'pointerup' || !target || target === row) return;
        field.value = row.dataset.providerId + ':' + target.dataset.providerId;
        field.dispatchEvent(new Event('change', { bubbles: true }));
    }
    list.addEventListener('pointermove', e => {
        if (e.pointerId !== id) return;
        y = e.clientY;
        if (!tick && Math.abs(y - event.clientY) < 4) return;
        row.classList.add('dragging');
        select();
        if (!tick) tick = requestAnimationFrame(scroll);
    }, options);
    for (const type of ['pointerup','pointercancel','lostpointercapture']) list.addEventListener(type, finish, options);
    window.addEventListener('blur', finish, options);
    window.addEventListener('keydown', e => { if (e.key === 'Escape') finish(); }, options);
});
