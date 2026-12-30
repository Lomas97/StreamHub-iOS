using Foundation;
using AVFoundation;
using AVKit;
using CoreMedia;
using System.Globalization;
using System.Text.Json;
using StreamHub.Mobile;
using StreamHub.Services;
using UIKit;
using WebKit;

namespace StreamHub.iOS;

internal sealed class ProviderPlayer : IProviderPlayer
{
    public string NativeActionTitle => "Abrir reproductor con AirPlay";
    // Con un servidor, el vídeo que pide su página pasa al reproductor de StreamHub (ProviderMediaHandler + MediaRelay).
    public bool SupportsOwnPlayer => true;
    public bool CanOpenNative(PlaybackSource source) => AirPlaySource.CanPlay(source);

    // Mi reproductor a pantalla completa: la app gira a horizontal (y vuelve a vertical al salir), como en Android.
    public void SetImmersive(bool on) => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (!OperatingSystem.IsIOSVersionAtLeast(16)) return;
        var scene = UIApplication.SharedApplication.ConnectedScenes.OfType<UIWindowScene>().FirstOrDefault();
        if (scene is null) return;
        scene.RequestGeometryUpdate(new UIWindowSceneGeometryPreferencesIOS(on ? UIInterfaceOrientationMask.Landscape : UIInterfaceOrientationMask.Portrait), _ => { });
        foreach (var window in scene.Windows) window.RootViewController?.SetNeedsUpdateOfSupportedInterfaceOrientations();
    });

    public void SelectionFeedback()
    {
        if (HapticFeedback.Default.IsSupported) HapticFeedback.Default.Perform(HapticFeedbackType.Click);
    }
    public Task OpenNativeAsync(Uri url, double seconds) => PresentNativeAsync(url, seconds, null);

    public Task OpenNativeWithProgressAsync(PlaybackSource source, string title, double seconds, ProviderPlayback playback) =>
        PresentNativeAsync(source.Url ?? throw new InvalidOperationException("La fuente no tiene una URL directa."), seconds, playback);

    private static Task PresentNativeAsync(Uri url, double seconds, ProviderPlayback? playback) => MainThread.InvokeOnMainThreadAsync(() =>
    {
        VerifyUrl(url);
        var parent = CurrentWindow();
        var audio = AVAudioSession.SharedInstance();
        if (!audio.SetCategory(AVAudioSessionCategory.Playback, AVAudioSessionMode.MoviePlayback,
                AVAudioSessionRouteSharingPolicy.LongFormVideo, default, out _) ||
            !audio.SetActive(true, out _))
            throw new InvalidOperationException("No se pudo preparar la salida de audio de iOS.");
        using var address = new NSUrl(url.AbsoluteUri);
        var av = new AVPlayer(address) { AllowsExternalPlayback = true };
        var controller = new NativeMediaController(av, seconds, playback) { ModalPresentationStyle = UIModalPresentationStyle.FullScreen };
        parent.PresentViewController(controller, true, controller.Start);
    });

    public Task OpenAsync(Uri url, string title, ProviderPlayback? playback = null)
    {
        VerifyUrl(url);
        return MainThread.InvokeOnMainThreadAsync(() =>
        {
            CurrentWindow().PresentViewController(new ProviderView(url, title, playback), true, null);
        });
    }

    private static void VerifyUrl(Uri url)
    {
        if (url is not { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 })
            throw new InvalidOperationException("Origen del reproductor no válido.");
    }

    private static UIViewController CurrentWindow()
    {
        var parent = UIApplication.SharedApplication.ConnectedScenes.OfType<UIWindowScene>()
            .SelectMany(scene => scene.Windows).FirstOrDefault(item => item.IsKeyWindow)?.RootViewController;
        if (parent is null || parent.PresentedViewController is not null)
            throw new InvalidOperationException("La ventana del reproductor no está disponible.");
        return parent;
    }
}

internal sealed class NativeMediaController(AVPlayer player, double resumeSeconds, ProviderPlayback? playback) : UIViewController
{
    private AVPlayerViewController? controls;
    private UILabel? status;
    private NSTimer? monitor;
    private double lastPosition = -1;
    private bool finished;
    private bool waitingToStart;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        var root = View!;
        root.BackgroundColor = UIColor.Black;
        var close = UIButton.FromType(UIButtonType.System);
        close.SetTitle("Volver", UIControlState.Normal);
        close.TouchUpInside += (_, _) => DismissViewController(true, null);
        var picker = new AVRoutePickerView(CoreGraphics.CGRect.Empty)
        {
            PrioritizesVideoDevices = true,
            AccessibilityLabel = "AirPlay",
            TintColor = UIColor.White
        };
        status = new UILabel { TextColor = UIColor.White, TextAlignment = UITextAlignment.Center, Lines = 2 };
        var toolbar = new UIStackView(new UIView[] { close, status, picker }) { Spacing = 12 };
        controls = new AVPlayerViewController { Player = player, ShowsPlaybackControls = true };
        AddChildViewController(controls);
        var layout = new UIStackView(new UIView[] { toolbar, controls.View! })
        {
            Axis = UILayoutConstraintAxis.Vertical, TranslatesAutoresizingMaskIntoConstraints = false
        };
        root.AddSubview(layout);
        controls.DidMoveToParentViewController(this);
        var guide = root.SafeAreaLayoutGuide;
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            layout.TopAnchor.ConstraintEqualTo(guide.TopAnchor),
            layout.BottomAnchor.ConstraintEqualTo(guide.BottomAnchor),
            layout.LeadingAnchor.ConstraintEqualTo(guide.LeadingAnchor, 10),
            layout.TrailingAnchor.ConstraintEqualTo(guide.TrailingAnchor, -10),
            toolbar.HeightAnchor.ConstraintEqualTo(48),
            picker.WidthAnchor.ConstraintEqualTo(48)
        });
        RefreshState();
        monitor = NSTimer.CreateRepeatingScheduledTimer(TimeSpan.FromSeconds(2), _ => RefreshState());
    }

    internal void Start()
    {
        waitingToStart = true;
        RefreshState();
    }

    private void RefreshState()
    {
        if (finished) return;
        var item = player.CurrentItem;
        if (waitingToStart && item?.Status == AVPlayerItemStatus.ReadyToPlay)
        {
            waitingToStart = false;
            if (resumeSeconds > 0 && double.IsFinite(resumeSeconds) && resumeSeconds < item.Duration.Seconds)
            {
                player.Seek(CMTime.FromSeconds(resumeSeconds, 600), _ => MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (!finished) player.Play();
                }));
            }
            else player.Play();
        }
        if (status is not null)
            status.Text = item?.Status == AVPlayerItemStatus.Failed ? "No se pudo reproducir esta fuente."
                : player.ExternalPlaybackActive ? "AirPlay activo" : waitingToStart ? "Cargando vídeo…" : "";
        var seconds = player.CurrentTime.Seconds;
        var duration = item?.Duration.Seconds ?? 0;
        if (playback is null || !double.IsFinite(seconds) || !double.IsFinite(duration) ||
            seconds <= 0 || duration <= 0 || seconds == lastPosition) return;
        lastPosition = seconds;
        _ = SaveProgressAsync(Math.Min(seconds, duration), duration, seconds >= duration);
    }

    private async Task SaveProgressAsync(double seconds, double duration, bool ended)
    {
        try { await playback!.Progress(seconds, duration, ended); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
    }

    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);
        if (finished || (!IsBeingDismissed && PresentingViewController is not null)) return;
        RefreshState();
        finished = true;
        monitor?.Invalidate();
        monitor?.Dispose();
        monitor = null;
        player.Pause();
        if (controls is not null) controls.Player = null;
        player.Dispose();
    }
}

internal sealed class ProviderView(Uri url, string title, ProviderPlayback? playback) : UIViewController
{
    private WKWebView? browser;
    private ProviderWindows.LocalPlayer? localPlayer;
    private bool framed = ProviderWindows.PreferFrame(url);
    private ProviderNavigation? navigation;
    private WKUIDelegate? windowPolicy;
    private UILabel? status;
    private string? documentHost;
    private int? documentStatus;
    // Only a fixed state enum crosses the frame boundary. No native bridge, DOM text or source URLs.
    private const string FrameState = """
        (() => {
            const hosts = ['streamplay.to','straemplay.org','powvideo.org','powwideo.org'];
            if (self === top) {
                if (location.href !== 'about:blank' && location.hostname !== '127.0.0.1') return;
                addEventListener('message', e => {
                    if (e.source !== document.querySelector('iframe')?.contentWindow ||
                        !hosts.some(h => e.origin === 'https://' + h)) return;
                    if (['sin-video','no-encontrado','error-video','cargando','listo','reproduciendo','marco-interno'].includes(e.data))
                        document.documentElement.dataset.streamhubFrame = e.data;
                });
                return;
            }
            if (parent !== top || !hosts.includes(location.hostname)) return;
            let previous;
            const sample = () => {
                const v = document.querySelector('video');
                const state = v ? v.error ? 'error-video' : v.readyState < 2 ? 'cargando' :
                    v.paused ? 'listo' : 'reproduciendo' :
                    /\bnot found\b/i.test(document.body?.innerText?.slice(0,500) || '') ? 'no-encontrado' :
                    document.querySelector('iframe') ? 'marco-interno' : 'sin-video';
                if (state !== previous) parent.postMessage(state, '*');
                previous = state;
            };
            sample();
            const timer = setInterval(sample, 1500);
            addEventListener('pagehide', () => clearInterval(timer), {once:true});
        })();
        """;
    private string? navigationIssue;
    private NSTimer? monitor;
    private double lastPosition = -1;
    private bool lastEnded;
    private bool resuming;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        var root = View!;
        root.BackgroundColor = UIColor.Black;
        var close = UIButton.FromType(UIButtonType.System);
        close.SetTitle("‹", UIControlState.Normal);
        close.AccessibilityLabel = "Volver";
        close.TitleLabel!.Font = UIFont.SystemFontOfSize(31);
        close.WidthAnchor.ConstraintEqualTo(44).Active = true;
        close.TouchUpInside += async (_, _) => await DismissAfterSampleAsync();
        var heading = new UILabel { Text = playback?.Title ?? title, TextColor = UIColor.White, TextAlignment = UITextAlignment.Left,
            Font = UIFont.SystemFontOfSize(16, UIFontWeight.Semibold),
            LineBreakMode = UILineBreakMode.TailTruncation };
        heading.SetContentCompressionResistancePriority((float)UILayoutPriority.DefaultLow, UILayoutConstraintAxis.Horizontal);
        var controls = new UIStackView(new UIView[] { close, heading }) { Distribution = UIStackViewDistribution.Fill, Spacing = 6 };
        if (playback is not null)
        {
            var picker = new AVRoutePickerView(CoreGraphics.CGRect.Empty)
            {
                PrioritizesVideoDevices = true,
                AccessibilityLabel = "AirPlay",
                TintColor = UIColor.White
            };
            picker.WidthAnchor.ConstraintEqualTo(44).Active = true;
            controls.AddArrangedSubview(picker);
        }
        if (playback is { Sources.Count: > 1, SwitchSource: not null })
        {
            var server = UIButton.FromType(UIButtonType.System);
            server.SetTitle("Servidor", UIControlState.Normal);
            server.TitleLabel!.Font = UIFont.SystemFontOfSize(15, UIFontWeight.Semibold);
            server.AccessibilityLabel = "Cambiar servidor";
            server.SetContentHuggingPriority((float)UILayoutPriority.Required, UILayoutConstraintAxis.Horizontal);
            server.TouchUpInside += (_, _) => ShowSources(server);
            controls.AddArrangedSubview(server);
        }
        if (playback?.Shortcut is not null)
        {
            shortcut = UIButton.FromType(UIButtonType.System);
            shortcut.TitleLabel!.Font = UIFont.SystemFontOfSize(15, UIFontWeight.Bold);
            shortcut.SetTitleColor(UIColor.FromRGB(140, 240, 196), UIControlState.Normal);
            shortcut.SetContentHuggingPriority((float)UILayoutPriority.Required, UILayoutConstraintAxis.Horizontal);
            shortcut.Hidden = true;
            shortcut.TouchUpInside += (_, _) => RunShortcut();
            controls.AddArrangedSubview(shortcut);
        }
        var more = UIButton.FromType(UIButtonType.System);
        more.SetTitle("•••", UIControlState.Normal);
        more.AccessibilityLabel = "Opciones del reproductor";
        more.WidthAnchor.ConstraintEqualTo(44).Active = true;
        more.TouchUpInside += (_, _) => ShowOptions(more);
        controls.AddArrangedSubview(more);
        controls.TintColor = UIColor.FromRGB(137, 240, 192);
        controls.BackgroundColor = UIColor.FromRGB(20, 25, 32);
        status = new UILabel { TextColor = UIColor.White, Lines = 2, TextAlignment = UITextAlignment.Center, Hidden = true };
        // This browser has no Blazor script bridge and shares no website data with the application's WebView.
        using var config = new WKWebViewConfiguration
        {
            WebsiteDataStore = WKWebsiteDataStore.NonPersistentDataStore,
            AllowsInlineMediaPlayback = true,
            AllowsAirPlayForMediaPlayback = true,
            AllowsPictureInPictureMediaPlayback = true,
            // El arranque automático (PlayerAutoPlay) puede dar al play sin que se toque la pantalla.
            MediaTypesRequiringUserActionForPlayback = WKAudiovisualMediaTypes.None
        };
        // DNS seguro (operadoras que cortan HDFull): el visor sale por el intermediario local con xdp.es.
        StreamHub.Services.SecureDnsIos.Apply(config.WebsiteDataStore);
        config.Preferences.JavaScriptCanOpenWindowsAutomatically = false;
        if (ProviderWindows.DesktopEmbed(url))
        {
            // Keep WKUIDelegate and navigation policy in charge of all new windows.
            config.DefaultWebpagePreferences = new WKWebpagePreferences { PreferredContentMode = WKContentMode.Desktop };
            config.UserContentController.AddUserScript(new WKUserScript(new NSString(FrameState),
                WKUserScriptInjectionTime.AtDocumentEnd, false));
        }
        else
            config.UserContentController.AddUserScript(new WKUserScript(new NSString(ProviderWindows.BlockPopups),
                WKUserScriptInjectionTime.AtDocumentStart, false));
        if (OperatingSystem.IsIOSVersionAtLeast(16))
            config.Preferences.ElementFullscreenEnabled = true;
        config.UserContentController.AddUserScript(new WKUserScript(new NSString(ProviderPagePresentation.FitViewport),
            WKUserScriptInjectionTime.AtDocumentEnd, true));
        // Arranque automático en cada marco: insiste hasta que el vídeo reproduce y espera mientras hay una verificación.
        config.UserContentController.AddUserScript(new WKUserScript(new NSString(StreamHub.Services.PlayerAutoPlay.Script),
            WKUserScriptInjectionTime.AtDocumentEnd, false));
        // Doble toque para avanzar/retroceder, también dentro de los iframes del reproductor.
        config.UserContentController.AddUserScript(new WKUserScript(new NSString(ProviderWindows.DoubleTapSeek),
            WKUserScriptInjectionTime.AtDocumentEnd, false));
        if (url.IdnHost == "koddo.to")
            config.UserContentController.AddUserScript(new WKUserScript(new NSString(ProviderPresentation.Koddo),
                WKUserScriptInjectionTime.AtDocumentEnd, true));
        if (ProviderPagePresentation.For(url) is { } presentation)
            config.UserContentController.AddUserScript(new WKUserScript(new NSString(presentation),
                WKUserScriptInjectionTime.AtDocumentStart, true));
        if (playback is not null)
        {
            mediaHandler = new ProviderMediaHandler(NoticeMedia, NoticeState);
            config.UserContentController.AddScriptMessageHandler(mediaHandler, ProviderMediaHandler.Name);
            config.UserContentController.AddUserScript(new WKUserScript(new NSString(ProviderMediaHandler.Script),
                WKUserScriptInjectionTime.AtDocumentStart, false));
        }
        if (playback?.Skin is not null)
            config.UserContentController.AddUserScript(new WKUserScript(new NSString(StreamHub.Services.OwnSkinScript.Value),
                WKUserScriptInjectionTime.AtDocumentStart, false));
        browser = new WKWebView(CoreGraphics.CGRect.Empty, config) { BackgroundColor = UIColor.Black };
        // Inspector de Safari (o ios-webkit-debug-proxy en Windows) con el iPhone por cable: para ver por qué falla un servidor.
        if (OperatingSystem.IsIOSVersionAtLeast(16, 4)) browser.Inspectable = true;
        browser.ScrollView.ContentInsetAdjustmentBehavior = UIScrollViewContentInsetAdjustmentBehavior.Never;
        windowPolicy = new ProviderWindowPolicy();
        browser.UIDelegate = windowPolicy;
        navigation = new ProviderNavigation(url,
            (code, host) =>
            {
                documentHost = host.IdnHost;
                documentStatus = code;
                if (code >= 400 && playback?.Rejected is { } reject)
                    _ = reject(ProviderWindows.HttpIssue(host, code, framed));
            },
            issue => { navigationIssue = issue; Report(issue); });
        browser.NavigationDelegate = navigation;
        var layout = new UIStackView(new UIView[] { controls, status, browser })
        {
            Axis = UILayoutConstraintAxis.Vertical, Distribution = UIStackViewDistribution.Fill,
            TranslatesAutoresizingMaskIntoConstraints = false,
        };
        root.AddSubview(layout);
        var guide = root.SafeAreaLayoutGuide;
        NSLayoutConstraint.ActivateConstraints(new[]
        {
            layout.TopAnchor.ConstraintEqualTo(guide.TopAnchor),
            layout.BottomAnchor.ConstraintEqualTo(guide.BottomAnchor),
            layout.LeadingAnchor.ConstraintEqualTo(guide.LeadingAnchor),
            layout.TrailingAnchor.ConstraintEqualTo(guide.TrailingAnchor),
            controls.HeightAnchor.ConstraintEqualTo(48)
        });
        LoadProvider();
        if (playback is not null) monitor = NSTimer.CreateRepeatingScheduledTimer(TimeSpan.FromSeconds(4), timer => { StartSkin(); _ = SamplePlaybackAsync(); });
        if (playback?.AutoNext is not null)
        {
            var opened = DateTime.UtcNow;
            failover = NSTimer.CreateRepeatingScheduledTimer(TimeSpan.FromSeconds(3), _ => CheckFailover(opened));
        }
    }

    // Servidor automático: si este servidor da un error claro en los primeros 25 s (HTTP, vídeo roto, «not found»,
    // o el reproductor interno no encuentra vídeo), se cierra el visor y se abre el siguiente. Si llega a reproducir o
    // el usuario abre el selector, deja de vigilar.
    private NSTimer? failover;
    private bool advancing;

    private void StopFailover()
    {
        failover?.Invalidate();
        failover?.Dispose();
        failover = null;
    }

    private void CheckFailover(DateTime opened)
    {
        if (browser is null || advancing || playback?.AutoNext is not { } next) { StopFailover(); return; }
        var elapsed = DateTime.UtcNow - opened;
        if (elapsed > TimeSpan.FromSeconds(25)) { StopFailover(); return; }
        browser.EvaluateJavaScript("""
            (() => {
                const videos = [...document.querySelectorAll('video')];
                return JSON.stringify({ playing: videos.some(v => v.currentTime > 0 || (!v.paused && v.readyState > 1)),
                    broken: videos.length > 0 && videos.every(v => v.error),
                    frame: document.documentElement.dataset.streamhubFrame ?? null,
                    notFound: !videos.length && /\bnot found\b|file (was )?(deleted|removed)|video not found/i.test(document.body?.innerText?.slice(0,600) || '') });
            })()
            """, (value, error) =>
        {
            if (value is not NSString text || advancing) return;
            try
            {
                using var data = JsonDocument.Parse(text.ToString());
                var root = data.RootElement;
                if (root.GetProperty("playing").GetBoolean()) { StopFailover(); return; }
                var frame = root.GetProperty("frame").ValueKind == JsonValueKind.String ? root.GetProperty("frame").GetString() : null;
                var failed = documentStatus >= 400 || navigationIssue is not null || root.GetProperty("broken").GetBoolean() ||
                    root.GetProperty("notFound").GetBoolean() || frame is "error-video" or "no-encontrado" ||
                    frame == "sin-video" && elapsed > TimeSpan.FromSeconds(15);
                if (!failed) return;
                advancing = true;
                StopFailover();
                Report("Este servidor no funciona. Probando el siguiente…");
                BeginInvokeOnMainThread(async () =>
                {
                    await Task.Delay(900);
                    await DismissAfterSampleAsync(() => { _ = next(); });
                });
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
        });
    }

    // El cambio de servidor se elige aquí mismo: el visor se cierra y se abre ya en el servidor nuevo.
    private void ShowSources(UIButton anchor)
    {
        if (playback is not { Sources: { Count: > 0 } sources, SwitchSource: { } change }) return;
        StopFailover();
        var menu = UIAlertController.Create("Servidor", null, UIAlertControllerStyle.ActionSheet);
        for (var index = 0; index < sources.Count; index++)
        {
            var choice = index;
            var label = choice == playback.CurrentSource ? "✓ " + sources[choice] : sources[choice];
            menu.AddAction(UIAlertAction.Create(label, UIAlertActionStyle.Default, action =>
            {
                if (choice == playback.CurrentSource) return;
                BeginInvokeOnMainThread(async () => await DismissAfterSampleAsync(() => { _ = change(choice); }));
            }));
        }
        menu.AddAction(UIAlertAction.Create("Cancelar", UIAlertActionStyle.Cancel, null));
        if (menu.PopoverPresentationController is { } popover)
        {
            popover.SourceView = anchor;
            popover.SourceRect = anchor.Bounds;
        }
        PresentViewController(menu, true, null);
    }

    private void ShowOptions(UIButton anchor)
    {
        var menu = UIAlertController.Create(title, null, UIAlertControllerStyle.ActionSheet);
        if (playback?.OpenPanel is { } openPanel)
        {
            void Open(string panel)
            {
                BeginInvokeOnMainThread(async () => await DismissAfterSampleAsync(() => { _ = openPanel(panel); }));
            }
            if (playback.HasEpisodes) menu.AddAction(UIAlertAction.Create("Episodios", UIAlertActionStyle.Default, _ => Open("episodes")));
            if (playback.SwitchSource is null)
                menu.AddAction(UIAlertAction.Create("Cambiar servidor", UIAlertActionStyle.Default, _ => Open("sources")));
        }
        if (ProviderWindows.CanFrame(url))
            menu.AddAction(UIAlertAction.Create(framed ? "Usar visor" : "Usar marco", UIAlertActionStyle.Default, _ =>
            {
                framed = !framed;
                LoadProvider();
            }));
        else if (url.IdnHost is "koddo.to" or "flystream.net" or "vivarium.st")
            menu.AddAction(UIAlertAction.Create("Recargar", UIAlertActionStyle.Default, _ => LoadProvider()));

        if (browser is not null)
            menu.AddAction(UIAlertAction.Create("Audio", UIAlertActionStyle.Default, _ => BeginInvokeOnMainThread(() => ShowAudio(anchor))));
        menu.AddAction(UIAlertAction.Create("Copiar diagnóstico", UIAlertActionStyle.Default, _ => CopyDiagnostics()));
        menu.AddAction(UIAlertAction.Create("Cancelar", UIAlertActionStyle.Cancel, null));
        if (menu.PopoverPresentationController is { } popover)
        {
            popover.SourceView = anchor;
            popover.SourceRect = anchor.Bounds;
        }
        PresentViewController(menu, true, null);
    }

    // Pistas de audio del vídeo de la página. En el iPhone el HLS lo reproduce WebKit, no hls.js: menús como el de Koddo
    // solo cambian pistas de hls.js y aquí no hacen nada. La pista se cambia en el propio <video> (audioTracks).
    private const string AudioVideo = "[...document.querySelectorAll('video')].find(x => x.audioTracks && x.audioTracks.length > 1) || document.querySelector('video')";

    private void ShowAudio(UIButton anchor)
    {
        browser?.EvaluateJavaScript($$"""
            (() => {
                const v = {{AudioVideo}};
                const list = v && v.audioTracks;
                if (!list) return JSON.stringify([]);
                const out = [];
                for (let i = 0; i < list.length; i++) out.push([String(list[i].label || ''), String(list[i].language || ''), !!list[i].enabled]);
                return JSON.stringify(out);
            })()
            """, (value, _) => BeginInvokeOnMainThread(() =>
        {
            var tracks = new List<(string Label, bool Enabled)>();
            try
            {
                if (value is NSString text)
                {
                    using var data = JsonDocument.Parse(text.ToString());
                    foreach (var item in data.RootElement.EnumerateArray())
                        tracks.Add((AudioLabel(item[0].GetString(), item[1].GetString(), tracks.Count), item[2].GetBoolean()));
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
            if (tracks.Count < 2)
            {
                Report("Este reproductor no ofrece otras pistas de audio.");
                return;
            }
            var menu = UIAlertController.Create("Audio", null, UIAlertControllerStyle.ActionSheet);
            for (var index = 0; index < tracks.Count; index++)
            {
                var choice = index;
                menu.AddAction(UIAlertAction.Create((tracks[choice].Enabled ? "✓ " : "") + tracks[choice].Label, UIAlertActionStyle.Default, _ =>
                    browser?.EvaluateJavaScript($$"""
                        (() => {
                            const v = {{AudioVideo}};
                            const list = v && v.audioTracks;
                            if (!list || {{choice}} >= list.length) return false;
                            for (let i = 0; i < list.length; i++) list[i].enabled = i === {{choice}};
                            return true;
                        })()
                        """, (_, _) => { })));
            }
            menu.AddAction(UIAlertAction.Create("Cancelar", UIAlertActionStyle.Cancel, null));
            if (menu.PopoverPresentationController is { } popover)
            {
                popover.SourceView = anchor;
                popover.SourceRect = anchor.Bounds;
            }
            PresentViewController(menu, true, null);
        }));
    }

    private static string AudioLabel(string? label, string? language, int index)
    {
        var code = (language ?? "").Split('-')[0].ToLowerInvariant();
        var name = code switch
        {
            "es" or "spa" => "Español", "en" or "eng" => "Inglés", "fr" or "fra" or "fre" => "Francés", "de" or "deu" or "ger" => "Alemán",
            "it" or "ita" => "Italiano", "pt" or "por" => "Portugués", "ja" or "jpn" => "Japonés", "ko" or "kor" => "Coreano",
            "hi" or "hin" => "Hindi", "" => null, _ => language
        };
        var text = (label ?? "").Trim();
        if (text.Length > 0 && name is not null && !text.Contains(name, StringComparison.OrdinalIgnoreCase)) return $"{text} ({name})";
        return text.Length > 0 ? text : name ?? $"Pista {index + 1}";
    }

    private void LoadProvider()
    {
        if (browser is null) return;
        if (status is not null) status.Hidden = true;
        documentHost = null;
        documentStatus = null;
        navigationIssue = null;
        using var address = new NSUrl(url.AbsoluteUri);
        using var request = url.IdnHost == "koddo.to" || ProviderWindows.CanFrame(url)
            ? new NSUrlRequest(address, NSUrlRequestCachePolicy.ReloadIgnoringLocalCacheData, 20)
            : new NSUrlRequest(address);
        browser.StopLoading();
        if (navigation is not null) navigation.Framed = framed;
        if (framed && ProviderWindows.DesktopEmbed(url))
        {
            try { localPlayer ??= new ProviderWindows.LocalPlayer(url); }
            catch (System.Net.Sockets.SocketException)
            {
                Report("No se pudo iniciar el marco local del reproductor.");
                return;
            }
            if (navigation is not null) navigation.LocalPlayer = localPlayer.Address;
            using var localAddress = new NSUrl(localPlayer.Address.AbsoluteUri);
            using var localRequest = new NSUrlRequest(localAddress);
            browser.LoadRequest(localRequest);
        }
        else if (framed && ProviderWindows.Frame(url) is { } frame) browser.LoadHtmlString(frame, null);
        else browser.LoadRequest(request);
    }

    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);
        if (!IsBeingDismissed && PresentingViewController is not null) return;
        monitor?.Invalidate();
        monitor?.Dispose();
        monitor = null;
        StopFailover();
        // Al cerrar (atrás, deslizar o cambiar de servidor) el vídeo se para ya: StopLoading no detiene lo que suena,
        // y el WKWebView seguiría reproduciendo de fondo hasta liberarse.
        var web = browser;
        web?.SetAllMediaPlaybackSuspended(true, null);
        web?.CloseAllMediaPresentations(null);
        var sample = dismissing ? Task.CompletedTask : SamplePlaybackAsync();
        web?.StopLoading();
        _ = ReleaseBrowserAsync(web, sample);
        localPlayer?.Dispose();
        localPlayer = null;
        if (browser is not null) browser.NavigationDelegate = null;
        if (browser is not null) browser.UIDelegate = null;
        navigation?.Dispose();
        windowPolicy?.Dispose();
        navigation = null;
        windowPolicy = null;
    }

    // Se espera a guardar la posición (lee el vídeo) y luego se descarga la página y se libera la vista.
    private async Task ReleaseBrowserAsync(WKWebView? web, Task sample)
    {
        if (web is null) return;
        await Task.WhenAny(sample, Task.Delay(TimeSpan.FromSeconds(2)));
        BeginInvokeOnMainThread(() =>
        {
            web.StopLoading();
            web.LoadHtmlString("<html></html>", null);
            web.Configuration.UserContentController.RemoveAllUserScripts();
            web.Configuration.UserContentController.RemoveScriptMessageHandler(ProviderMediaHandler.Name);
            web.RemoveFromSuperview();
            if (ReferenceEquals(browser, web)) browser = null;
            web.Dispose();
        });
    }

    private void Report(string text)
    {
        if (status is null) return;
        status.Text = text;
        status.Hidden = false;
    }

    private bool dismissing;

    // «Mi reproductor encima»: el documento de arriba recibe la configuración y la pasa a sus marcos; se monta en el que tenga la
    // película (vídeo de más de 10 min en marcha). Se repite porque la página puede cambiar de documento.
    private void StartSkin()
    {
        if (playback?.Skin is not { } skin || browser is not { } web || ownHanded || dismissing) return;
        web.EvaluateJavaScript("window.__streamHubSkinStart && window.__streamHubSkinStart(" + skin + ")", (_, _) => { });
    }

    // ---------- Mi reproductor (como en Android): el vídeo que pide la página, por el intermediario del aparato ----------
    private ProviderMediaHandler? mediaHandler;
    private string? capturedMedia, capturedReferer, capturedAgent;
    private bool capturedHls, capturedVideo, ownHanded;

    private void NoticeMedia(string url, string page, string agent, bool video)
    {
        if (ownHanded || !Uri.TryCreate(url, UriKind.Absolute, out var address) || !MediaRelay.IsPublic(address)) return;
        var path = address.AbsolutePath.ToLowerInvariant();
        var hls = path.EndsWith(".m3u8") || path.EndsWith("/master.txt");
        var file = Path.GetFileName(path);
        var host = address.IdnHost;
        // Tráileres (IMDb, YouTube, Vimeo) y trozos de un HLS en fMP4 (init.mp4, seg-1.mp4…) no son la película.
        if (host.EndsWith("imdb.com", StringComparison.Ordinal) || host.Contains("youtube", StringComparison.Ordinal) ||
            host.EndsWith("vimeocdn.com", StringComparison.Ordinal)) return;
        if (!video && !hls && (file.StartsWith("init", StringComparison.Ordinal) || file.StartsWith("seg", StringComparison.Ordinal) || capturedHls)) return;
        // Lo que reproduce el propio vídeo de la página manda; si no, las sublistas de calidad no pisan la maestra del mismo servidor.
        if (capturedVideo && !video) return;
        if (!video && capturedMedia is { } previous && capturedHls == hls && Uri.TryCreate(previous, UriKind.Absolute, out var old) && old.Host == address.Host) return;
        if (video && capturedVideo && capturedMedia == address.AbsoluteUri) return;
        capturedMedia = address.AbsoluteUri;
        capturedHls = hls;
        capturedVideo = video;
        Console.WriteLine("[StreamHub] visor: vídeo de la página " + (hls ? "HLS " : "MP4 ") + address.IdnHost + address.AbsolutePath);
        capturedReferer = Uri.TryCreate(page, UriKind.Absolute, out var referer) && referer.Scheme is "https" or "http" ? referer.AbsoluteUri : url;
        capturedAgent = agent.Length is > 0 and < 512 ? agent : null;
    }

    // La película ya en marcha en la página (más de 10 min: no un tráiler ni un anuncio) y su vídeo apuntado: pasa a mi
    // reproductor en el mismo minuto (o en el guardado si la página empezó desde el principio) y se cierra el visor.
    // Último minuto que mandó el guion de los marcos (el vídeo suele ir en un marco de otro sitio, que el visor no puede leer).
    private (double Seconds, double Duration, bool Ended, DateTime At)? frameState;

    private void NoticeState(double seconds, double duration, bool ended)
    {
        if (seconds > 0 && duration > 0 && seconds <= duration + 2) frameState = (Math.Min(seconds, duration), duration, ended, DateTime.UtcNow);
        if (ended) return;
        if (ownHanded || dismissing || duration < 600 || seconds <= 0 || seconds > duration || playback?.OwnPlayer is not { } own ||
            capturedMedia is not { } media || !Uri.TryCreate(media, UriKind.Absolute, out var source) ||
            browser?.Configuration.WebsiteDataStore.HttpCookieStore is not { } store || MediaRelay.Local is not { } relay) return;
        ownHanded = true;
        Console.WriteLine($"[StreamHub] visor: pasa a mi reproductor en {seconds:0}/{duration:0} s");
        var at = playback.ResumeSeconds > seconds + 8 && playback.ResumeSeconds < duration - 30 ? playback.ResumeSeconds : seconds;
        var referer = capturedReferer;
        var agent = capturedAgent;
        var hls = capturedHls;
        store.GetAllCookies(cookies =>
        {
            var jar = cookies.Select(c => (Domain: c.Domain.TrimStart('.').ToLowerInvariant(), Host: !c.Domain.StartsWith('.'), c.Path, c.Name, c.Value, c.IsSecure)).ToArray();
            string? Cookie(Uri target)
            {
                var host = target.IdnHost.ToLowerInvariant();
                var found = jar.Where(c => (c.Host ? host == c.Domain : host == c.Domain || host.EndsWith("." + c.Domain, StringComparison.Ordinal)) &&
                    target.AbsolutePath.StartsWith(string.IsNullOrEmpty(c.Path) ? "/" : c.Path, StringComparison.Ordinal) &&
                    (!c.IsSecure || target.Scheme == "https")).Select(c => c.Name + "=" + c.Value).ToArray();
                return found.Length > 0 ? string.Join("; ", found) : null;
            }
            var local = relay.Publish(source, referer, agent, Cookie);
            // La página suelta su vídeo antes: algunos servidores solo dejan una descarga a la vez (429 con el .mp4 de 7Movies).
            browser?.SetAllMediaPlaybackSuspended(true, null);
            browser?.StopLoading();
            browser?.LoadHtmlString("<html></html>", null);
            monitor?.Invalidate();
            StopFailover();
            _ = HandAsync(own, new OwnPlayerVideo(local, hls, at, source, referer, duration));
        });
    }

    // El visor se cierra antes de dar el vídeo a mi reproductor: si este falla enseguida, la app vuelve a abrir la página
    // del servidor y iOS no deja presentar otra vista mientras esta sigue en pantalla («No se pudo abrir la vista del proveedor»).
    private async Task HandAsync(Func<OwnPlayerVideo, Task> own, OwnPlayerVideo video)
    {
        await Task.Delay(300);
        dismissing = true;
        var closed = new TaskCompletionSource();
        (PresentingViewController ?? this).DismissViewController(true, () => closed.TrySetResult());
        await Task.WhenAny(closed.Task, Task.Delay(3000));
        try { await own(video); }
        catch (Exception ex) { Console.WriteLine("[StreamHub] visor: mi reproductor no lo aceptó: " + ex.Message); }
    }

    private async Task DismissAfterSampleAsync(Action? completion = null)
    {
        if (dismissing) return;
        dismissing = true;
        try { await SamplePlaybackAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (TimeoutException) { }
        (PresentingViewController ?? this).DismissViewController(true, completion);
    }

    private Task SamplePlaybackAsync()
    {
        if (playback is null || browser is null ||
            url.IdnHost == "jkanime.net" && browser.Url?.AbsoluteString != url.AbsoluteUri) return Task.CompletedTask;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        browser.EvaluateJavaScript("""
            (() => {
                const videos = [...(document.querySelector('[data-streamhub-native-shell]') || document).querySelectorAll('video')];
                const video = videos.find(v => !v.paused && v.readyState > 1) || videos.find(v => v.currentTime > 0 && v.readyState > 1);
                return JSON.stringify(video && Number.isFinite(video.duration) && video.duration > 0
                    ? [video.currentTime, video.duration, video.ended] : null);
            })()
            """, async (value, _) =>
        {
            try
            {
                double seconds, duration;
                bool ended, inFrame = false;
                using var data = value is NSString text ? JsonDocument.Parse(text.ToString()) : null;
                if (data is { RootElement: { ValueKind: JsonValueKind.Array } root } && root.GetArrayLength() == 3)
                    (seconds, duration, ended) = (root[0].GetDouble(), root[1].GetDouble(), root[2].GetBoolean());
                else if (frameState is { } state && DateTime.UtcNow - state.At < TimeSpan.FromSeconds(8))
                    (seconds, duration, ended, inFrame) = (state.Seconds, state.Duration, state.Ended, true);
                else return;
                if (seconds <= 0 || duration <= 0 || seconds > duration) return;
                if (!resuming && monitor is not null && playback.ResumeSeconds > seconds + 8 && playback.ResumeSeconds < duration)
                {
                    resuming = true;
                    var target = playback.ResumeSeconds.ToString("R", CultureInfo.InvariantCulture);
                    browser?.EvaluateJavaScript(inFrame
                        ? $"window.__streamHubSeek && window.__streamHubSeek({target})"
                        : $"(() => {{ const v = [...document.querySelectorAll('video')].find(x => !x.paused && x.readyState > 1); if (v) v.currentTime = {target}; }})()", (_, _) => { });
                    return;
                }
                resuming = true;
                UpdateShortcut(seconds, duration);
                if (seconds == lastPosition && ended == lastEnded) return;
                lastPosition = seconds;
                lastEnded = ended;
                await playback.Progress(seconds, duration, ended);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ObjectDisposedException or IOException) { }
            finally { done.TrySetResult(); }
        });
        return done.Task;
    }

    // «Saltar intro» / «Siguiente episodio»: se actualiza con cada muestra del vídeo.
    private UIButton? shortcut;
    private ViewerShortcut? currentShortcut;

    private void UpdateShortcut(double seconds, double duration)
    {
        if (shortcut is null || playback?.Shortcut is not { } find) return;
        var next = find(seconds, duration);
        BeginInvokeOnMainThread(() =>
        {
            currentShortcut = next;
            shortcut.Hidden = next is null;
            if (next is not null) shortcut.SetTitle(next.Label, UIControlState.Normal);
        });
    }

    private void RunShortcut()
    {
        if (currentShortcut is not { } action) return;
        shortcut!.Hidden = true;
        currentShortcut = null;
        if (action.SeekTo is { } target)
        {
            var at = target.ToString("R", CultureInfo.InvariantCulture);
            browser?.EvaluateJavaScript($"(() => {{ const v = [...document.querySelectorAll('video')].find(x => x.readyState > 0 && x.currentTime > 0); if (v) v.currentTime = {at}; }})()", (_, _) => { });
        }
        else if (action.Run is { } run) _ = DismissAfterSampleAsync(() => { _ = run(); });
    }

    private void CopyDiagnostics()
    {
        browser?.EvaluateJavaScript("""
            (() => {
                const videos = [...document.querySelectorAll('video')];
                const video = videos.find(v => !v.paused && v.readyState > 1) || videos.find(v => v.readyState > 0) || videos[0];
                const url = video?.currentSrc || '';
                const path = url.split(/[?#]/, 1)[0];
                return JSON.stringify({ interior: document.documentElement.dataset.streamhubFrame ?? null,
                    noEncontrado: !videos.length && /\bnot found\b/i.test(document.body?.innerText?.slice(0,500) || ''),
                    frames: document.querySelectorAll('iframe').length, videos: videos.length,
                    segundos: video ? Math.floor(video.currentTime) : null, estado: video?.readyState ?? null,
                    pausado: video?.paused ?? null, errorVideo: video?.error?.code ?? null,
                    fuente: url.startsWith('blob:') ? 'blob' : /\.m3u8$/i.test(path) ? 'hls'
                        : /\.mp4$/i.test(path) ? 'mp4' : url ? 'otra' : null,
                    bloqueado: !!video && (video.disableRemotePlayback || video.getAttribute('x-webkit-airplay') === 'deny'),
                    selector: typeof video?.webkitShowPlaybackTargetPicker === 'function',
                    destinoInalambrico: video?.webkitCurrentPlaybackTargetIsWireless ?? null });
            })()
            """, (result, error) =>
        {
            var media = result is NSString message && error is null ? message.ToString() : "sin datos WebKit";
            var routes = string.Join(", ", AVAudioSession.SharedInstance().CurrentRoute.Outputs.Select(output => output.PortType.ToString()));
            UIPasteboard.General.String = $"StreamHub iOS {NSBundle.MainBundle.ObjectForInfoDictionary("CFBundleShortVersionString")}\n" +
                $"Proveedor: {title}\nModo: {(framed ? "marco" : "visor")}\nHost: {url.IdnHost}\nDestino: {documentHost ?? "sin respuesta"}\nHTTP: {documentStatus?.ToString() ?? "sin respuesta"}\n" +
                $"Navegación: {navigationIssue ?? "sin error de documento"}\nSalida de audio iOS: {routes}\nVídeo: {media}";
            Report("Diagnóstico copiado.");
        });
    }
}

internal sealed class ProviderWindowPolicy : WKUIDelegate
{
    public override WKWebView? CreateWebView(WKWebView webView, WKWebViewConfiguration configuration,
        WKNavigationAction navigationAction, WKWindowFeatures windowFeatures) => null;
}

internal sealed class ProviderNavigation(Uri origin, Action<int, Uri> status, Action<string> report) : WKNavigationDelegate
{
    private readonly string host = origin.IdnHost;
    public bool Framed { get; set; }
    public Uri? LocalPlayer { get; set; }
    public override void DecidePolicy(WKWebView webView, WKNavigationAction action, Action<WKNavigationActionPolicy> decide)
    {
        var target = action.TargetFrame;
        var url = action.Request.Url;
        if (target is null)
        {
            decide(WKNavigationActionPolicy.Cancel);
            return;
        }
        if (target.MainFrame && Framed && LocalPlayer is { } local && url?.AbsoluteString == local.AbsoluteUri)
        {
            decide(WKNavigationActionPolicy.Allow);
            return;
        }
        if (target.MainFrame && !(url?.AbsoluteString == "about:blank" && Framed) &&
            (!Uri.TryCreate(url?.AbsoluteString, UriKind.Absolute, out var address) || !ProviderWindows.Allows(origin, address, Framed)))
        {
            report($"Se bloqueó una redirección de {host} a otro sitio.");
            decide(WKNavigationActionPolicy.Cancel);
            return;
        }
        decide(url?.Scheme is "https" or "about" or "blob" ? WKNavigationActionPolicy.Allow : WKNavigationActionPolicy.Cancel);
    }

    public override void DecidePolicy(WKWebView webView, WKNavigationResponse response, Action<WKNavigationResponsePolicy> decide)
    {
        if (response.Response is NSHttpUrlResponse http &&
            Uri.TryCreate(http.Url?.AbsoluteString, UriKind.Absolute, out var address) && address.Scheme == "https" &&
            (response.IsForMainFrame || Framed && ProviderWindows.IsPlayerNavigation(origin, address)))
        {
            status((int)http.StatusCode, address);
            if (http.StatusCode >= 400) report(ProviderWindows.HttpIssue(address, (long)http.StatusCode, Framed));
        }
        decide(response.CanShowMimeType ? WKNavigationResponsePolicy.Allow : WKNavigationResponsePolicy.Cancel);
    }

    public override void DidFailProvisionalNavigation(WKWebView webView, WKNavigation navigation, NSError error)
        => ReportFailure(error, "antes de cargar el documento");

    public override void DidFailNavigation(WKWebView webView, WKNavigation navigation, NSError error)
        => ReportFailure(error, "durante la carga del documento");

    private void ReportFailure(NSError error, string stage)
    {
        if (error.Code == -999) return;

        var message = $"{host} no cargó. WebKit: {error.Domain} ({error.Code}).";
        if (host is "koddo.to" or "vivarium.st" or "flystream.net" || ProviderWindows.CanFrame(origin))
            message += $" Etapa: {stage}. {ConnectionDetails(error)}";
        report(message);
    }

    private static string ConnectionDetails(NSError error)
    {
        using var underlyingKey = new NSString("NSUnderlyingError");
        using var urlKey = new NSString("NSErrorFailingURLKey");
        using var urlStringKey = new NSString("NSErrorFailingURLStringKey");
        string? failedHost = null;
        var causes = new List<string>();
        NSError? current = error;
        for (var depth = 0; current is not null && depth < 5; depth++)
        {
            var info = current.UserInfo;
            if (failedHost is null)
            {
                var address = (info?[urlKey] as NSUrl)?.AbsoluteString ?? (info?[urlStringKey] as NSString)?.ToString();
                if (Uri.TryCreate(address, UriKind.Absolute, out var failedUri) && failedUri.Scheme == "https"
                    && failedUri.HostNameType == UriHostNameType.Dns)
                    failedHost = failedUri.IdnHost;
            }
            if (depth > 0)
            {
                var domain = current.Domain;
                var safeDomain = domain.Length is > 0 and <= 128 &&
                    domain.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-');
                causes.Add($"{(safeDomain ? domain : "dominio omitido")} ({current.Code})");
            }
            // UserInfo can contain private URLs and other metadata. Only read the keys above.
            current = info?[underlyingKey] as NSError;
        }
        return $"Host que falló: {failedHost ?? "no informado"}. " +
            $"Error subyacente: {(causes.Count > 0 ? string.Join(" > ", causes) : "no informado")}.";
    }
}
