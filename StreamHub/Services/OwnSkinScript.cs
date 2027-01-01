namespace StreamHub.Services;

/// <summary>
/// «Mi reproductor encima» (escritorio y visor del iPhone): para los servidores cuyo vídeo no puede ir al reproductor de StreamHub,
/// su página sigue cargando y reproduciendo el vídeo, pero se ve solo la imagen con los controles de StreamHub encima. La
/// configuración (estilo, CSS, título, iconos) la da la página de StreamHub con streamHubOwnPlayer.skinConfig().
/// </summary>
public static class OwnSkinScript
{
    public const string Value = """
        (() => {
            if (window.__streamHubSkinLoaded) return;
            window.__streamHubSkinLoaded = true;
            let cfg = null, timer = 0, root = null, video = null, idle = 0, mountedAt = 0;
            // hls.js de la página (FlyStream): se apunta qué instancia lleva cada vídeo para enseñar sus audios y subtítulos.
            const patchHls = H => {
                try {
                    const proto = H?.prototype;
                    if (!proto || proto.__streamHubHls || typeof proto.attachMedia !== 'function') return H;
                    Object.defineProperty(proto, '__streamHubHls', { value: true });
                    const attach = proto.attachMedia;
                    proto.attachMedia = function (media) {
                        try { Object.defineProperty(media, '__streamHubHls', { value: this, configurable: true }); } catch { }
                        return attach.apply(this, arguments);
                    };
                } catch { }
                return H;
            };
            try {
                let current = patchHls(window.Hls);
                const own = Object.getOwnPropertyDescriptor(window, 'Hls');
                if (!own || own.configurable)
                    Object.defineProperty(window, 'Hls', { configurable: true, get: () => current, set: value => { current = patchHls(value); } });
            } catch { }
            // Peticiones de subtítulos de StreamHub («Añadir subtítulos», otra versión): a la página de StreamHub, que los busca.
            // En el visor aparte (sin mensajes al escritorio), el documento de arriba la deja en __streamHubSkinAsk y el escritorio la recoge.
            const ask = (action, value) => {
                const message = { kind: 'streamhub-skin-subs', action: String(action), value: String(value || '') };
                if (window === top) window.__streamHubSkinAsk = message;
                else { try { top.postMessage(message, '*'); } catch { } }
            };
            addEventListener('message', event => {
                if (window !== top || event.data?.kind !== 'streamhub-skin-subs' || event.source === window) return;
                window.__streamHubSkinAsk = { kind: 'streamhub-skin-subs', action: String(event.data.action), value: String(event.data.value || '') };
            });
            const relayDown = config => {
                for (const frame of document.querySelectorAll('iframe'))
                    try { frame.contentWindow.postMessage({ kind: 'streamhub-skin', cfg: config }, '*'); } catch { }
            };
            const begin = config => {
                if (!config || typeof config !== 'object') return;
                cfg = config;
                relayDown(config);
                if (!timer) timer = setInterval(scan, 700);
            };
            window.__streamHubSkinStart = begin;
            addEventListener('message', event => {
                if (event.data?.kind !== 'streamhub-skin' || window === top || event.source !== parent) return;
                begin(event.data.cfg);
            });
            // La película: el vídeo largo (más de 10 min) que ya se ve; los tráileres y anuncios no cuentan.
            const pick = () => [...document.querySelectorAll('video')]
                .filter(v => v.duration > 600 && v.readyState >= 2 && (v.currentTime > 0.3 || !v.paused))
                .sort((a, b) => b.videoWidth * b.videoHeight - a.videoWidth * a.videoHeight)[0];
            const clock = s => {
                s = Math.max(0, Math.floor(s || 0));
                const h = Math.floor(s / 3600), m = Math.floor(s % 3600 / 60), x = s % 60;
                return (h ? h + ':' + String(m).padStart(2, '0') : m) + ':' + String(x).padStart(2, '0');
            };
            const fixVideo = () => {
                if (!video) return;
                const s = video.style;
                for (const [k, v] of [['position', 'absolute'], ['inset', '0'], ['left', '0'], ['top', '0'], ['width', '100%'], ['height', '100%'],
                    ['max-width', 'none'], ['max-height', 'none'], ['object-fit', 'contain'], ['background', '#000'], ['transform', 'none'],
                    ['z-index', '0'], ['opacity', '1'], ['visibility', 'visible'], ['display', 'block'], ['margin', '0']])
                    if (s.getPropertyValue(k) !== v || s.getPropertyPriority(k) !== 'important') s.setProperty(k, v, 'important');
                if (video.controls) video.controls = false;
                // Los subtítulos los pinta StreamHub: ninguna pista del vídeo se dibuja por su cuenta (salían dos veces).
                for (const t of video.textTracks) if (t.mode === 'showing') t.mode = 'hidden';
                if (video.parentNode !== root) root.prepend(video);
                if (!root.isConnected) document.documentElement.append(root);
            };
            // Subtítulos: los de StreamHub (FrameSubtitles los deja en __streamHubOwnCues) o los del servidor (pistas de su hls.js
            // o del vídeo). Se pintan aquí, con el minuto de la película; las pistas del vídeo se quedan sin dibujar.
            let mode = null, serverSub = -1, requested = false, autoDone = false, parsed = [];
            // Ajuste a mano de los de StreamHub (son de otra copia del vídeo): menú «Sincronizar» o teclas G/H; por página.
            const shiftKey = 'streamhub-skin-shift|' + location.hostname + location.pathname;
            let shift = (() => { try { const v = Number(localStorage.getItem(shiftKey)); return Number.isFinite(v) ? v : 0; } catch { return 0; } })();
            let shiftNotice = '', shiftUntil = 0;
            const shiftText = v => (v >= 0 ? '+' : '−') + Math.abs(v).toFixed(1).replace('.', ',') + ' s';
            const nudge = delta => {
                shift = Math.round((shift + delta) * 100) / 100;
                try { localStorage.setItem(shiftKey, String(shift)); } catch { }
                shiftNotice = 'Subtítulos ' + shiftText(shift);
                shiftUntil = Date.now() + 2500;
            };
            const names = (() => { try { return new Intl.DisplayNames(['es'], { type: 'language' }); } catch { return null; } })();
            const language = (lang, name) => {
                const code = String(lang || '').toLowerCase().split(/[-_]/)[0];
                let text = '';
                try { text = code && code !== 'und' ? names?.of(code) || '' : ''; } catch { }
                text = text ? text[0].toUpperCase() + text.slice(1) : '';
                return text && name && !new RegExp(text, 'i').test(name) && name.length < 30 ? text + ' (' + name + ')' : text || name || 'Pista';
            };
            const spanish = t => /^(es|spa)/i.test(t?.lang || '') || /espa|castell|latino/i.test(t?.name || '');
            const ownCues = () => {
                const wanted = window.__streamHubOwnCues;
                return wanted && Array.isArray(wanted.cues) && wanted.cues.length ? wanted : null;
            };
            const hlsOf = () => video?.__streamHubHls || null;
            const nativeTracks = () => video ? [...video.textTracks].filter(t => /subtitles|captions/.test(t.kind) &&
                !/^Subtítulos de |StreamHub/i.test(t.label || '') && !window.__streamHubOwnTracks?.has?.(t)) : [];
            const serverTracks = () => {
                const page = pageItems('subtitles');
                if (page.length) return page.map(x => ({ i: 1000 + x.i, label: x.label, lang: '', name: x.label, page: x }));
                const h = hlsOf();
                if (h?.subtitleTracks?.length) return h.subtitleTracks.map((t, i) => ({ i, lang: t.lang, name: t.name, label: language(t.lang, t.name) }));
                return nativeTracks().map((t, i) => ({ i, lang: t.language, name: t.label, label: language(t.language, t.label) }));
            };
            const audioTracks = () => {
                if (pageAudio.length) return pageAudio;
                const h = hlsOf();
                if (h?.audioTracks?.length) return h.audioTracks.map((t, i) => ({ i, lang: t.lang, name: t.name, label: language(t.lang, t.name), on: h.audioTrack === i }));
                const list = video?.audioTracks;
                return list ? [...list].map((t, i) => ({ i, lang: t.language, name: t.label, label: language(t.language, t.label), on: t.enabled })) : [];
            };
            // Reproductores de página con su propio menú (FlyStream, «reelPlayer»: sus doblajes y subtítulos no van en hls.js):
            // se leen sus opciones y se pulsan; sus subtítulos se toman de su capa de texto.
            let pageAudio = [];
            const pageItems = kind => [...document.querySelectorAll('.rp__settings-screen--' + kind + ' .rp__menu-item')]
                .map(el => ({ el, label: el.textContent.trim().replace(/\s+/g, ' ') }))
                .filter(x => x.label && !/no disponible|^desactivad|^doblaje$/i.test(x.label))
                .map((x, i) => ({ i, el: x.el, label: x.label, on: x.el.classList.contains('is-active') || x.el.getAttribute('aria-checked') === 'true' }));
            const probeAudio = () => {
                const opener = [...document.querySelectorAll('.rp__settings-screen--audio .rp__menu-item')].find(el => /^doblaje$/i.test(el.textContent.trim()));
                try { opener?.click(); } catch { }
                setTimeout(() => {
                    const items = pageItems('audio');
                    const tile = [...document.querySelectorAll('.rp__settings-tile')].find(b => /audio/i.test(b.querySelector('.rp__settings-tile-label')?.textContent || ''));
                    const original = tile?.querySelector('.rp__settings-tile-value')?.textContent.trim();
                    pageAudio = items.length ? [...(original && !items.some(x => x.label === original) ? [{ i: -1, label: original + ' (original)', on: !items.some(x => x.on) }] : []), ...items] : [];
                    document.querySelector('.rp__settings-screen--audio .rp__settings-back')?.click();
                }, 600);
            };
            const pageCaption = () => document.querySelector('.rp__caption-layer')?.innerText.trim() || '';
            const effective = () => mode ?? (ownCues() && ownCues().show !== false ? 'hub' : 'off');
            const chooseServer = index => {
                const h = hlsOf();
                parsed = [];
                serverSub = index;
                const page = serverTracks().find(x => x.i === index)?.page;
                if (page) { try { page.el.click(); } catch { } }
                else if (h?.subtitleTracks?.length) {
                    try { h.subtitleTrack = index; h.subtitleDisplay = true; } catch { }
                } else nativeTracks().forEach((t, i) => { t.mode = i === index ? 'hidden' : 'disabled'; });
                mode = 'server';
            };
            const chooseAudio = index => {
                const page = pageAudio.find(x => x.i === index);
                if (page) {
                    if (page.el) { try { page.el.click(); } catch { } }
                    else pageItems('audio').find(x => x.on)?.el.click();
                    pageAudio.forEach(x => { x.on = x === page; });
                    return;
                }
                const h = hlsOf();
                if (h?.audioTracks?.length) { try { h.audioTrack = index; } catch { } }
                else if (video?.audioTracks) [...video.audioTracks].forEach((t, i) => { t.enabled = i === index; });
            };
            const listen = () => {
                const h = hlsOf();
                if (!h || h.__streamHubSkinCues) return;
                try {
                    Object.defineProperty(h, '__streamHubSkinCues', { value: true });
                    h.on('hlsCuesParsed', (_, data) => {
                        if (data?.type !== 'subtitles' || !Array.isArray(data.cues)) return;
                        for (const cue of data.cues) if (!parsed.some(c => c.startTime === cue.startTime && c.text === cue.text)) parsed.push(cue);
                        if (parsed.length > 20000) parsed.splice(0, parsed.length - 20000);
                    });
                    h.on('hlsSubtitleTrackSwitch', () => { parsed = []; });
                } catch { }
            };
            const cuesAt = (list, now) => {
                const out = [];
                for (const cue of list) {
                    const start = Number(cue.start ?? cue.startTime), end = Number(cue.end ?? cue.endTime);
                    if (start <= now && end > now) out.push(String(cue.text || '').replace(/<[^>]+>/g, ''));
                }
                return out;
            };
            const cueText = () => {
                if (!video) return '';
                const now = video.currentTime, current = effective();
                if (Date.now() < shiftUntil) return shiftNotice;
                if (current === 'hub') return ownCues() ? cuesAt(ownCues().cues, now - shift).join('\n') : '';
                if (current !== 'server') return '';
                if (serverTracks().find(x => x.i === serverSub)?.page) return pageCaption();
                // Solo la pista elegida: con varias pistas activas (el iPhone deja muchas en «hidden») salían todas a la vez.
                const chosen = nativeTracks()[serverSub];
                const native = chosen && chosen.mode !== 'disabled' ? [...(chosen.activeCues || [])].map(c => String(c.text || '').replace(/<[^>]+>/g, '')) : [];
                return (native.length ? native : cuesAt(parsed, now)).join('\n');
            };
            // Si el audio no es español y el servidor trae subtítulos en español, se ponen esos (antes que los de StreamHub).
            const autoServer = () => {
                if (autoDone || mode !== null || !video) return;
                const subs = serverTracks();
                if (!subs.length) return;
                autoDone = true;
                const audio = audioTracks().find(a => a.on);
                const es = subs.find(spanish);
                if (es && !(audio && spanish(audio))) chooseServer(es.i);
            };
            // Bandera del idioma (las da StreamHub en cfg.flags) o su código.
            const baseLang = (lang, name) => {
                const value = String(lang || '').toLowerCase().replace('_', '-');
                if (/^pt-br/.test(value) || /brasil|brazil/i.test(name || '')) return 'pt-br';
                const code = value.split(/[-_]/)[0];
                if (code && code !== 'und') return { eng: 'en', spa: 'es', fre: 'fr', fra: 'fr', ger: 'de', deu: 'de', ita: 'it', por: 'pt' }[code] || code;
                const text = String(name || '').toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '');
                return /espan|castell|latino|spanish/.test(text) ? 'es' : /ingl|english/.test(text) ? 'en' : /franc|french/.test(text) ? 'fr' :
                    /italian/.test(text) ? 'it' : /portug/.test(text) ? 'pt' : /alem|german/.test(text) ? 'de' : 'und';
            };
            const flagHtml = lang => cfg?.flags?.[lang] ? '<span class="own-flag">' + cfg.flags[lang] + '</span>'
                : '<span class="own-flag own-flag--code">' + String(lang || '?').slice(0, 3).toUpperCase().replace(/[^A-Z-]/g, '') + '</span>';
            const langName = code => { try { const n = code && code !== 'und' ? names?.of(code) : ''; return n ? n[0].toUpperCase() + n.slice(1) : 'Otros'; } catch { return 'Otros'; } };
            // Por idioma (español primero, luego inglés); un idioma con varios abre su lista.
            const groups = entries => {
                const map = new Map();
                for (const entry of entries) { const k = entry.lang || 'und'; if (!map.has(k)) map.set(k, []); map.get(k).push(entry); }
                const order = k => k === 'es' ? 0 : k === 'en' ? 1 : 2;
                return [...map.entries()].sort((a, b) => order(a[0]) - order(b[0]) || langName(a[0]).localeCompare(langName(b[0]), 'es'))
                    .map(([k, list]) => list.length === 1 ? { ...list[0], flag: k } :
                        { flag: k, label: langName(k) + ' (' + list.length + ')', selected: list.some(x => x.selected), children: list });
            };
            const showMenu = (anchor, heading, items, parent, keep) => {
                const menu = root.querySelector('.own-player__menu');
                if (!parent && !keep && !menu.hidden && menu.dataset.for === anchor.dataset.own) { menu.hidden = true; return; }
                menu.dataset.for = anchor.dataset.own;
                menu.replaceChildren();
                if (parent) {
                    const back = document.createElement('button');
                    back.type = 'button';
                    back.className = 'own-menu__back';
                    back.textContent = '‹ ' + heading;
                    back.onclick = e => { e.stopPropagation(); showMenu(anchor, parent.heading, parent.items, parent.parent, true); };
                    menu.append(back);
                } else {
                    const head = document.createElement('p');
                    head.textContent = heading;
                    menu.append(head);
                }
                for (const item of items) {
                    const option = document.createElement('button');
                    option.type = 'button';
                    option.setAttribute('role', item.children ? 'menuitem' : 'menuitemradio');
                    if (item.children) { option.classList.add('own-menu__group'); if (item.selected) option.classList.add('own-menu__group--on'); }
                    else option.setAttribute('aria-checked', String(!!item.selected));
                    if (item.flag) option.insertAdjacentHTML('afterbegin', flagHtml(item.flag));
                    const text = document.createElement('span');
                    text.textContent = item.label;
                    option.append(text);
                    option.onclick = e => {
                        e.stopPropagation();
                        if (item.children) { showMenu(anchor, item.label.replace(/ \(\d+\)$/, ''), item.children, { heading, items, parent }); return; }
                        if (item.stay) { item.choose(); const again = item.stay(); showMenu(anchor, again.heading, again.items, parent, true); wake(); paint(); return; }
                        item.choose(); menu.hidden = true; wake(); paint(); anchor.focus();
                    };
                    menu.append(option);
                }
                menu.hidden = false;
                (menu.querySelector('[aria-checked="true"], .own-menu__group--on') ?? menu.querySelector('button'))?.focus();
            };
            const subsMenu = () => {
                const current = effective(), hub = ownCues(), label = cfg?.subs?.label || '';
                const items = [{ label: 'Desactivados', selected: current === 'off', choose: () => { mode = 'off'; if (hub) hub.show = false; } }];
                const pick = (action, value) => () => { requested = true; mode = 'hub'; ask(action, value); };
                const koddo = cfg?.subs?.koddo || { list: [], active: '' };
                const hubKoddo = !!hub && koddo.active !== '';
                const extras = (cfg?.subs?.extras || []).map(extra => ({ label: extra.label, selected: false, choose: pick(extra.action, extra.value) }));
                // «Español - StreamHub» es solo para los de los proveedores de subtítulos; sus otras versiones van dentro.
                const ours = [];
                const useHub = { label: 'Español - StreamHub', selected: current === 'hub', choose: () => { mode = 'hub'; hub.show = true; } };
                if (hub && !hubKoddo) ours.push(extras.length
                    ? { flag: 'es', label: 'Español - StreamHub', selected: current === 'hub', children: [{ ...useHub, label: 'Español - StreamHub' + (label ? ' · ' + label : '') }, ...extras] }
                    : { ...useHub, flag: 'es' });
                else if (hubKoddo) ours.push({ flag: 'es', label: 'Español - StreamHub', selected: false, choose: pick('streamhub', '') });
                else ours.push(...extras.map(x => ({ ...x, flag: 'es', label: x.label.replace(/subtítulos en español/, 'Español - StreamHub') })));
                // Los de Koddo (su catálogo, para cualquier servidor) y los del servidor, por idioma; el español primero.
                const entries = [
                    ...(koddo.list.some(x => baseLang(x.lang) === 'en') ? [{ lang: 'es', label: 'Español (traducción automática)', selected: current === 'hub' && koddo.active === 'auto', choose: pick('koddo', 'auto') }] : []),
                    ...koddo.list.map(x => ({ lang: baseLang(x.lang), label: (x.name || langName(baseLang(x.lang))) + (x.hi ? ' · para sordos' : ''),
                        selected: current === 'hub' && koddo.active === String(x.i), choose: pick('koddo', String(x.i)) })),
                    ...serverTracks().map(t => ({ lang: baseLang(t.lang, t.name), label: t.label + (koddo.list.length ? ' · del servidor' : ''),
                        selected: current === 'server' && serverSub === t.i, choose: () => { if (hub) hub.show = false; chooseServer(t.i); } }))
                ];
                const grouped = groups(entries);
                items.push(...grouped.filter(x => x.flag === 'es'), ...ours, ...grouped.filter(x => x.flag !== 'es'));
                if (current === 'hub' && hub) {
                    const heading = () => 'Sincronizar: ' + shiftText(shift);
                    const list = () => [
                        { label: 'Adelantar 0,5 s (G)', choose: () => nudge(-0.5), stay: again },
                        { label: 'Retrasar 0,5 s (H)', choose: () => nudge(0.5), stay: again },
                        { label: 'Adelantar 2 s', choose: () => nudge(-2), stay: again },
                        { label: 'Retrasar 2 s', choose: () => nudge(2), stay: again },
                        { label: 'Sin ajuste', selected: shift === 0, choose: () => nudge(-shift), stay: again }
                    ];
                    function again() { return { heading: heading(), items: list() }; }
                    items.push({ label: heading(), selected: false, children: list() });
                }
                return items;
            };
            const scan = () => {
                if (!cfg) return;
                if (root) {
                    // La página cambia de vídeo (otro episodio, otro servidor): se vuelve a montar con el nuevo.
                    const next = pick();
                    if (next && next !== video) { unmount(); mount(next); return; }
                    fixVideo();
                    listen();
                    if (!pageAudio.length && Date.now() - mountedAt > 3000 && !root.dataset.probed && document.querySelector('.rp__settings-screen--audio')) {
                        root.dataset.probed = '1';
                        probeAudio();
                    }
                    autoServer();
                    // Pedidos desde el menú: los subtítulos de StreamHub se ponen en cuanto llegan.
                    if (requested && ownCues() && cfg?.subs?.state === 'listos') { requested = false; mode = 'hub'; ownCues().show = true; }
                    // Tráileres y anuncios de la página, por detrás: parados y sin sonido.
                    for (const other of document.querySelectorAll('video')) if (other !== video && !other.paused) { other.muted = true; other.pause(); }
                    paint();
                    return;
                }
                const found = pick();
                if (found) mount(found);
            };
            const unmount = () => { root?.remove(); root = null; video = null; mode = null; serverSub = -1; autoDone = false; parsed = []; pageAudio = []; };
            const button = name => root.querySelector('[data-own="' + name + '"]');
            const wake = () => {
                if (!root) return;
                root.classList.add('own-player--awake');
                clearTimeout(idle);
                idle = setTimeout(() => { if (video && !video.paused && root) root.classList.remove('own-player--awake'); }, 3000);
            };
            const mount = found => {
                video = found;
                mountedAt = Date.now();
                const style = document.createElement('style');
                style.textContent = String(cfg.css || '') +
                    '\n.own-player.own-player--skin{position:fixed!important;inset:0!important;z-index:2147483647!important;border-radius:0!important;}' +
                    '\nhtml.streamhub-skin,html.streamhub-skin body{overflow:hidden!important;}' +
                    '\n.own-player--skin video::cue{color:transparent!important;background:transparent!important;text-shadow:none!important;}' +
                    '\n.own-player--skin .own-player__cue{white-space:pre-line;}';
                root = document.createElement('div');
                root.className = 'own-player own-player--skin';
                root.dataset.style = cfg.style || 'nocturno';
                if (cfg.accent) root.style.setProperty('--accent', cfg.accent);
                root.tabIndex = -1;
                const i = cfg.icons || {};
                root.innerHTML = '<div class="own-player__shade"></div><div class="own-player__cue" hidden></div><div class="own-player__spinner" aria-hidden="true"></div>' +
                    '<div class="own-player__top"><span class="own-player__kicker">Estás viendo</span>' +
                    '<span class="own-player__chip" data-own="chip" role="button" tabindex="0"><i></i><span data-own-label></span></span></div>' +
                    '<div class="own-player__bottom"><div class="own-player__title"><strong></strong><span></span></div>' +
                    '<div class="own-player__timeline"><span data-own-time>0:00</span><div class="own-player__bar" role="slider" tabindex="0" aria-label="Posición">' +
                    '<div class="own-player__buffer"></div><div class="own-player__fill"></div><div class="own-player__knob"></div></div>' +
                    '<span data-own-duration>0:00</span></div><div class="own-player__controls">' +
                    '<button type="button" data-own="back" aria-label="Retroceder 10 segundos">' + (i.back10 || '−10') + '</button>' +
                    '<button type="button" data-own="play" class="own-player__main" aria-label="Pausa">' + (i.pause || '❚❚') + '</button>' +
                    '<button type="button" data-own="fwd" aria-label="Avanzar 10 segundos">' + (i.fwd10 || '+10') + '</button>' +
                    '<button type="button" data-own="prev" aria-label="Capítulo anterior" hidden>' + (i.prev || '⏮') + '</button>' +
                    '<button type="button" data-own="next" aria-label="Capítulo siguiente" hidden>' + (i.next || '⏭') + '</button>' +
                    '<button type="button" data-own="mute" aria-label="Silenciar">' + (i.volume || '♪') + '</button>' +
                    '<span class="own-player__space"></span>' +
                    '<button type="button" data-own="subs" class="own-player__pill">Subtítulos</button>' +
                    '<button type="button" data-own="audio" class="own-player__pill" hidden>Audio</button>' +
                    '<button type="button" data-own="full" aria-label="Pantalla completa">' + (i.full || '⛶') + '</button>' +
                    '</div></div><div class="own-player__menu" role="menu" hidden></div>';
                root.prepend(style);
                root.querySelector('.own-player__title strong').textContent = cfg.title || '';
                root.querySelector('.own-player__title span').textContent = cfg.episode || '';
                root.querySelector('[data-own-label]').textContent = cfg.label || 'StreamHub';
                document.documentElement.classList.add('streamhub-skin');
                fixVideo();
                const bar = root.querySelector('.own-player__bar');
                const toggle = () => video.paused ? video.play().catch(() => { }) : video.pause();
                const seek = delta => { if (Number.isFinite(video.duration)) video.currentTime = Math.max(0, Math.min(video.duration - 1, video.currentTime + delta)); wake(); };
                const fraction = e => { const r = bar.getBoundingClientRect(); return Math.max(0, Math.min(1, (e.clientX - r.left) / r.width)); };
                bar.addEventListener('pointerdown', e => {
                    if (!Number.isFinite(video.duration)) return;
                    bar.setPointerCapture(e.pointerId);
                    const move = ev => { video.currentTime = fraction(ev) * video.duration; };
                    move(e);
                    const up = () => { bar.removeEventListener('pointermove', move); bar.removeEventListener('pointerup', up); };
                    bar.addEventListener('pointermove', move);
                    bar.addEventListener('pointerup', up);
                });
                // Los clics no llegan a la página del servidor (ni a sus anuncios): la imagen pausa y reanuda.
                root.addEventListener('click', e => {
                    if (e.target.closest('button, [role="slider"], [role="button"], .own-player__menu')) return;
                    const menu = root.querySelector('.own-player__menu');
                    if (!menu.hidden) { menu.hidden = true; return; }
                    toggle(); wake();
                });
                root.addEventListener('dblclick', e => { if (!e.target.closest('button')) button('full').click(); });
                root.addEventListener('mousemove', wake);
                root.addEventListener('keydown', e => {
                    if (e.key === ' ' || e.key === 'k') { toggle(); e.preventDefault(); }
                    else if (e.key === 'ArrowLeft') { seek(-10); e.preventDefault(); }
                    else if (e.key === 'ArrowRight') { seek(10); e.preventDefault(); }
                    else if (e.key === 'f') button('full').click();
                    else if (e.key === 'm') button('mute').click();
                    else if ((e.key === 'g' || e.key === 'G') && effective() === 'hub') { nudge(-0.5); paint(); }
                    else if ((e.key === 'h' || e.key === 'H') && effective() === 'hub') { nudge(0.5); paint(); }
                    else if (e.key === 'Escape') root.querySelector('.own-player__menu').hidden = true;
                    e.stopPropagation();
                }, true);
                button('play').onclick = toggle;
                button('back').onclick = () => seek(-10);
                button('fwd').onclick = () => seek(10);
                button('mute').onclick = () => { video.muted = !video.muted; paint(); };
                button('full').onclick = () => document.fullscreenElement === root
                    ? document.exitFullscreen().catch(() => { }) : root.requestFullscreen().catch(() => { });
                // Capítulos (series) y «Reportar fallo» (en el servidor de arriba): los hace la página de StreamHub.
                button('prev').onclick = e => { e.stopPropagation(); ask('previous'); };
                button('next').onclick = e => { e.stopPropagation(); ask('next'); };
                const chip = root.querySelector('[data-own="chip"]');
                const chipMenu = () => {
                    if (!cfg?.report) return;
                    showMenu(chip, 'Servidor', [{ label: 'Reportar fallo de ' + (cfg.label || 'este servidor'), selected: false, choose: () => ask('report') }]);
                };
                chip.onclick = e => { e.stopPropagation(); chipMenu(); };
                chip.onkeydown = e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); e.stopPropagation(); chipMenu(); } };
                button('subs').onclick = e => { e.stopPropagation(); showMenu(button('subs'), 'Subtítulos', subsMenu()); };
                button('audio').onclick = e => {
                    e.stopPropagation();
                    showMenu(button('audio'), 'Audio', audioTracks().map(a => ({ label: a.label, selected: a.on, choose: () => chooseAudio(a.i) })));
                };
                root.addEventListener('pointerdown', e => {
                    const menu = root.querySelector('.own-player__menu');
                    if (!menu.hidden && !e.target.closest('.own-player__menu, .own-player__pill, .own-player__chip')) menu.hidden = true;
                });
                for (const name of ['waiting', 'seeking']) video.addEventListener(name, () => root?.classList.add('own-player--loading'));
                for (const name of ['playing', 'seeked', 'canplay']) video.addEventListener(name, () => root?.classList.remove('own-player--loading'));
                wake();
                root.focus({ preventScroll: true });
                // Con sonido: las páginas arrancan sin él (para poder empezar solas) y la espera del reproductor propio también
                // lo quita. Si el navegador no deja reproducir con sonido, sigue sin él y el botón lo enseña.
                if (video.muted) {
                    const wasPlaying = !video.paused;
                    video.muted = false;
                    setTimeout(() => {
                        if (!video || !wasPlaying || !video.paused) return;
                        video.play().catch(() => { video.muted = true; video.play().catch(() => { }); });
                    }, 300);
                }
                paint();
            };
            const paint = () => {
                if (!root || !video) return;
                const d = video.duration, t = video.currentTime, i = cfg.icons || {};
                const pct = d > 0 ? Math.min(100, t / d * 100) : 0;
                root.querySelector('.own-player__fill').style.width = pct + '%';
                root.querySelector('.own-player__knob').style.left = pct + '%';
                let buffered = 0;
                try { for (let n = 0; n < video.buffered.length; n++) if (video.buffered.start(n) <= t + 1) buffered = Math.max(buffered, video.buffered.end(n)); } catch { }
                root.querySelector('.own-player__buffer').style.width = (d > 0 ? Math.min(100, buffered / d * 100) : 0) + '%';
                root.querySelector('[data-own-time]').textContent = clock(t);
                root.querySelector('[data-own-duration]').textContent = d > 0 ? clock(d) : '';
                const paused = video.paused;
                const play = button('play');
                if (play.dataset.state !== String(paused)) {
                    play.dataset.state = String(paused);
                    play.innerHTML = paused ? (i.play || '▶') : (i.pause || '❚❚');
                    play.setAttribute('aria-label', paused ? 'Reproducir' : 'Pausa');
                    root.classList.toggle('own-player--paused', paused);
                    if (paused) root.classList.add('own-player--awake'); else wake();
                }
                const mute = button('mute');
                if (mute.dataset.state !== String(video.muted)) {
                    mute.dataset.state = String(video.muted);
                    mute.innerHTML = video.muted ? (i.muted || '×') : (i.volume || '♪');
                }
                button('prev').hidden = !cfg?.episodes?.previous;
                button('next').hidden = !cfg?.episodes?.next;
                const subs = button('subs'), current = effective(), state = cfg?.subs?.state || '';
                const track = serverTracks().find(x => x.i === serverSub);
                // Los de Koddo dicen su idioma; los de los proveedores, «Español - StreamHub».
                const hubLabel = () => {
                    const koddo = cfg?.subs?.koddo;
                    if (!koddo || koddo.active === '') return 'Español - StreamHub';
                    if (koddo.active === 'auto') return 'Español (automático)';
                    return langName(baseLang(koddo.list.find(x => String(x.i) === koddo.active)?.lang || 'es'));
                };
                subs.hidden = !ownCues() && !serverTracks().length && !cfg?.subs;
                subs.textContent = 'Subtítulos: ' + (requested && state === 'buscando' ? 'buscando…' : requested && state.startsWith('nada') ? (/descargas/.test(state) ? 'sin descargas hoy' : 'no encontrados') :
                    current === 'hub' ? hubLabel() : current === 'server' && track ? track.label : 'No');
                const audios = audioTracks(), audio = button('audio');
                audio.hidden = audios.length < 2;
                const on = audios.find(a => a.on);
                audio.textContent = 'Audio' + (on ? ': ' + on.label : '');
                const box = root.querySelector('.own-player__cue'), text = cueText();
                if (box.textContent !== text) box.textContent = text;
                box.hidden = !text;
                // Con los controles a la vista, los subtítulos suben por encima de ellos.
                const panel = root.querySelector('.own-player__bottom');
                const lift = root.classList.contains('own-player--awake') && panel ? Math.max(0, root.clientHeight - panel.offsetTop + 12) : 0;
                const bottom = lift ? lift + 'px' : '';
                if (box.style.bottom !== bottom) box.style.bottom = bottom;
            };
            setInterval(() => { if (root) paint(); }, 250);
        })();
        """;
}
