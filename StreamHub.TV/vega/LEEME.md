# StreamHub para Fire TV con Vega OS

App de Vega OS (React Native + WebView de Vega) que abre la interfaz TV del PC principal, igual que el lanzador de Samsung:
pide la dirección del PC, abre `/tv/index.html?platform=vega` y el televisor se vincula con un código que apruebas en el PC.

## Archivos
- `src/App.tsx` y `assets/image/streamhub_icon.png` (512×512) se superponen a la plantilla `vegaWebview` del SDK; del `manifest.toml` de la plantilla solo se cambian título, icono y servicios de vídeo y audio.
- `assets/launcher/`: lo genera el flujo a partir de `StreamHub.TV/tizen` (mismo lanzador, con `window.StreamHubPlatform = 'vega'`).
- `.github/workflows/vega-vpkg.yml`: compila el `.vpkg` en Ubuntu (GitHub Actions) con el SDK oficial y lo deja como artefacto.

## Compilar
El SDK de Vega solo existe para macOS y Ubuntu. En GitHub Actions: lanzar «StreamHub Vega VPKG» (workflow_dispatch).
A mano, en Ubuntu o macOS:

```sh
curl -fsSL https://sdk-installer.vega.labcollab.net/get_vvm.sh | bash && source ~/vega/env
vega project generate --template vegaWebview --name streamhub --packageId com.streamhub.tv --outputDir app
# copiar src/App.tsx y assets/ de esta carpeta sobre app/, el lanzador de tizen en app/assets/launcher, y poner título e icono en app/manifest.toml
cd app && npm install && npm run build:app
```

Salida: `build/<arquitectura>-release/streamhub_<arquitectura>.vpkg` (`armv7` para Fire TV Stick, `x86_64` para el simulador).

## Instalar en el Fire TV (necesita tu cuenta de Amazon Developer)
1. Fire TV → Ajustes → Mi Fire TV → Acerca de: pulsar Seleccionar 7 veces (opciones de desarrollador).
2. `vega devmode login` (inicia sesión con tu cuenta de Amazon Developer en el navegador).
3. `vega devmode enable-device --code <código que muestra el televisor>`
4. `vega device install-app --packagePath streamhub_armv7.vpkg` y `vega device launch-app --appName com.streamhub.tv.main`

## Simulador (Vega Virtual Device)
`vega virtual-device start`, luego `vega run-app build/x86_64-release/streamhub_x86_64.vpkg com.streamhub.tv.main -d VirtualDevice`.
Teclas: flechas = cruceta, Intro = Seleccionar, Esc = Atrás.

## Sin comprobar
- Si el WebView de Vega permite abrir `http://` de la red local desde la página local (`mixedContentMode='always'`); la documentación no lo dice.
- Reproducción de HLS/MP4 en el WebView: la documentación solo enumera códecs (H.264, H.265, VP9, AAC, Opus).
