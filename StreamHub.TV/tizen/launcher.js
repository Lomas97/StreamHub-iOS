// Lanzador de StreamHub para Samsung Tizen. ES5 a propósito (Tizen 4.0 = Chromium 56).
// Guarda solo la dirección del PC principal (sin credenciales: la vinculación la aprueba el PC y deja una
// cookie en el propio navegador del televisor) y abre la interfaz TV servida por el PC.
(function () {
  var VERSION = '1.0.0';
  var PORTS = [5080, 5081];
  var $ = function (id) { return document.getElementById(id); };
  var store = window.localStorage;
  // El mismo lanzador sirve para Tizen y para la app de Vega OS (que define window.StreamHubPlatform = 'vega').
  var PLATFORM = window.StreamHubPlatform || 'tizen';

  function show(id) {
    var ids = ['setup', 'leaving', 'connecting'];
    for (var i = 0; i < ids.length; i++) $(ids[i]).hidden = ids[i] !== id;
    var first = $(id).querySelector('input, button');
    if (first) first.focus();
  }

  function normalize(text) {
    text = (text || '').replace(/^\s+|\s+$/g, '').replace(/^https?:\/\//i, '').replace(/\/+$/, '');
    var m = /^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?::(\d+))?$/.exec(text);
    if (!m) return null;
    var o = [+m[1], +m[2], +m[3], +m[4]];
    for (var i = 0; i < 4; i++) if (o[i] > 255) return null;
    var priv = o[0] === 10 || (o[0] === 192 && o[1] === 168) || (o[0] === 172 && o[1] >= 16 && o[1] <= 31);
    var port = m[5] ? +m[5] : PORTS[0];
    if (!priv || PORTS.indexOf(port) < 0) return null;
    return 'http://' + o.join('.') + ':' + port;
  }

  // Comprobación sin CORS: una imagen pública del servidor.
  function probe(server, done) {
    var img = new Image(), finished = false;
    var timer = setTimeout(function () { end(false); }, 6000);
    function end(ok) { if (finished) return; finished = true; clearTimeout(timer); done(ok); }
    img.onload = function () { end(true); };
    img.onerror = function () { end(false); };
    img.src = server + '/streamhub-192.png?t=' + new Date().getTime();
  }

  function open(server) {
    show('connecting');
    probe(server, function (ok) {
      if (!ok) { setupWith('No responde ' + server + '. Comprueba que StreamHub está abierto en el PC y que el acceso de Samsung está permitido.'); return; }
      try { window.sessionStorage.setItem('streamhub-launched', '1'); } catch (e) { }
      location.href = server + '/tv/index.html?platform=' + PLATFORM + '&launcher=' + VERSION;
    });
  }

  function setupWith(message) {
    $('message').textContent = message || '';
    var saved = store.getItem('streamhub-server');
    $('address').value = saved ? saved.replace(/^http:\/\//, '') : '192.168.1.';
    show('setup');
  }

  function exit() {
    try { tizen.application.getCurrentApplication().exit(); } catch (e) { window.close(); }
  }

  $('form').onsubmit = function (e) {
    e.preventDefault();
    var server = normalize($('address').value);
    if (!server) { $('message').textContent = 'Escribe una dirección de la red de casa, por ejemplo 192.168.1.20.'; return; }
    store.setItem('streamhub-server', server);
    open(server);
  };
  $('stay').onclick = function () { open(store.getItem('streamhub-server')); };
  $('quit').onclick = exit;
  $('change').onclick = function () { setupWith(''); };

  // Mando: ↑/↓ recorren los controles; Atrás pregunta antes de salir (política de Samsung en la pantalla inicial).
  document.addEventListener('keydown', function (e) {
    var items = [].slice.call(document.querySelectorAll('section:not([hidden]) input, section:not([hidden]) button'));
    var i = items.indexOf(document.activeElement);
    if (e.keyCode === 40 && i < items.length - 1) { items[i + 1].focus(); e.preventDefault(); }
    else if (e.keyCode === 38 && i > 0) { items[i - 1].focus(); e.preventDefault(); }
    else if (e.keyCode === 10009 || (PLATFORM === 'vega' && e.keyCode === 27)) {
      e.preventDefault();
      if (!$('leaving').hidden) exit();
      else show('leaving');
    }
  });

  $('version').textContent = 'Lanzador ' + VERSION;
  var server = store.getItem('streamhub-server');
  var returning = false;
  try { returning = window.sessionStorage.getItem('streamhub-launched') === '1'; } catch (e) { }
  // Volver aquí desde StreamHub (Atrás en Inicio → «Salir») ofrece salir; el primer arranque abre el PC guardado.
  if (returning && server) show('leaving');
  else if (server) open(server);
  else setupWith('');
})();
