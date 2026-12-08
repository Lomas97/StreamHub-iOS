self.addEventListener('fetch', event => {
    if (event.request.mode !== 'navigate' || new URL(event.request.url).origin !== self.location.origin) return;
    event.respondWith(fetch(event.request).catch(() => new Response(
        '<!doctype html><html lang="es"><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>StreamHub sin conexión</title><body><h1>StreamHub sin conexión</h1><p>Comprueba que el servidor de StreamHub está en marcha.</p><a href="/">Volver a intentar</a></body></html>',
        { status: 503, headers: { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store' } }
    )));
});
