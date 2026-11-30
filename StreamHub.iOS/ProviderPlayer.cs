using Foundation;
using AVFoundation;
using AVKit;
using CoreMedia;
using System.Globalization;
using System.Text.Json;
using StreamHub.Mobile;
using UIKit;
using WebKit;

namespace StreamHub.iOS;

internal sealed class ProviderPlayer : IProviderPlayer
{
    public void SelectionFeedback()
    {
        if (HapticFeedback.Default.IsSupported) HapticFeedback.Default.Perform(HapticFeedbackType.Click);
    }
    public Task OpenNativeAsync(Uri url, double seconds) => MainThread.InvokeOnMainThreadAsync(() =>
    {
        VerifyUrl(url);
        var parent = CurrentWindow();
        using var address = new NSUrl(url.AbsoluteUri);
        var av = new AVPlayer(address) { AllowsExternalPlayback = true };
        var controller = new NativeMediaController(av);
        if (seconds > 0 && double.IsFinite(seconds)) av.Seek(CMTime.FromSeconds(seconds, 600));
        parent.PresentViewController(controller, true, av.Play);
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

internal sealed class NativeMediaController : AVPlayerViewController
{
    internal NativeMediaController(AVPlayer player) => Player = player;

    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);
        if (IsBeingDismissed || PresentingViewController is null) Player?.Pause();
    }
}

internal sealed class ProviderView(Uri url, string title, ProviderPlayback? playback) : UIViewController
{
    private WKWebView? browser;
    private ProviderNavigation? navigation;
    private WKUIDelegate? windowPolicy;
    private UILabel? status;
    private int? documentStatus;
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
        close.SetTitle("Volver", UIControlState.Normal);
        close.TouchUpInside += (_, _) => DismissViewController(true, null);
        var heading = new UILabel { Text = title, TextColor = UIColor.White, TextAlignment = UITextAlignment.Center,
            LineBreakMode = UILineBreakMode.TailTruncation };
        heading.SetContentCompressionResistancePriority((float)UILayoutPriority.DefaultLow, UILayoutConstraintAxis.Horizontal);
        var controls = new UIStackView(new UIView[] { close, heading }) { Distribution = UIStackViewDistribution.Fill, Spacing = 12 };
        var check = UIButton.FromType(UIButtonType.System);
        check.SetTitle("Copiar AirPlay", UIControlState.Normal);
        check.TouchUpInside += (_, _) => CheckVideo();
        controls.AddArrangedSubview(check);
        if (url.IdnHost == "koddo.to")
        {
            var retry = UIButton.FromType(UIButtonType.System);
            retry.SetTitle("Recargar", UIControlState.Normal);
            retry.TouchUpInside += (_, _) => LoadProvider();
            controls.AddArrangedSubview(retry);
        }
        status = new UILabel { TextColor = UIColor.White, Lines = 0, TextAlignment = UITextAlignment.Center, Hidden = true };
        // This browser has no Blazor script bridge and shares no website data with the application's WebView.
        using var config = new WKWebViewConfiguration
        {
            WebsiteDataStore = WKWebsiteDataStore.NonPersistentDataStore,
            AllowsInlineMediaPlayback = true,
            AllowsAirPlayForMediaPlayback = true,
            AllowsPictureInPictureMediaPlayback = true
        };
        config.Preferences.JavaScriptCanOpenWindowsAutomatically = false;
        if (OperatingSystem.IsIOSVersionAtLeast(16))
            config.Preferences.ElementFullscreenEnabled = true;
        if (url.IdnHost == "koddo.to")
            config.UserContentController.AddUserScript(new WKUserScript(new NSString(ProviderPresentation.Koddo),
                WKUserScriptInjectionTime.AtDocumentEnd, true));
        browser = new WKWebView(CoreGraphics.CGRect.Empty, config) { BackgroundColor = UIColor.Black };
        windowPolicy = new ProviderWindowPolicy();
        browser.UIDelegate = windowPolicy;
        navigation = new ProviderNavigation(url.IdnHost,
            code => documentStatus = code,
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
            layout.LeadingAnchor.ConstraintEqualTo(guide.LeadingAnchor, 10),
            layout.TrailingAnchor.ConstraintEqualTo(guide.TrailingAnchor, -10),
            controls.HeightAnchor.ConstraintEqualTo(42)
        });
        LoadProvider();
        if (playback is not null) monitor = NSTimer.CreateRepeatingScheduledTimer(TimeSpan.FromSeconds(4), _ => SamplePlayback());
    }

    private void LoadProvider()
    {
        if (browser is null) return;
        if (status is not null) status.Hidden = true;
        documentStatus = null;
        navigationIssue = null;
        using var address = new NSUrl(url.AbsoluteUri);
        using var request = url.IdnHost == "koddo.to"
            ? new NSUrlRequest(address, NSUrlRequestCachePolicy.ReloadIgnoringLocalCacheData, 20)
            : new NSUrlRequest(address);
        browser.LoadRequest(request);
    }

    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);
        if (!IsBeingDismissed && PresentingViewController is not null) return;
        monitor?.Invalidate();
        monitor?.Dispose();
        monitor = null;
        SamplePlayback();
        browser?.StopLoading();
        if (browser is not null) browser.NavigationDelegate = null;
        if (browser is not null) browser.UIDelegate = null;
        navigation?.Dispose();
        windowPolicy?.Dispose();
        navigation = null;
        windowPolicy = null;
    }

    private void Report(string text)
    {
        if (status is null) return;
        status.Text = text;
        status.Hidden = false;
    }

    private void SamplePlayback()
    {
        if (playback is null || browser is null) return;
        browser.EvaluateJavaScript("""
            (() => {
                const videos = [...document.querySelectorAll('video')];
                const video = videos.find(v => !v.paused && v.readyState > 1) || videos.find(v => v.currentTime > 0 && v.readyState > 1);
                return JSON.stringify(video && Number.isFinite(video.duration) && video.duration > 0
                    ? [video.currentTime, video.duration, video.ended] : null);
            })()
            """, async (value, _) =>
        {
            if (value is not NSString text) return;
            try
            {
                using var data = JsonDocument.Parse(text.ToString());
                if (data.RootElement.ValueKind != JsonValueKind.Array || data.RootElement.GetArrayLength() != 3) return;
                var seconds = data.RootElement[0].GetDouble();
                var duration = data.RootElement[1].GetDouble();
                var ended = data.RootElement[2].GetBoolean();
                if (seconds <= 0 || duration <= 0 || seconds > duration) return;
                if (!resuming && monitor is not null && playback.ResumeSeconds > seconds + 8 && playback.ResumeSeconds < duration)
                {
                    resuming = true;
                    var target = playback.ResumeSeconds.ToString("R", CultureInfo.InvariantCulture);
                    browser?.EvaluateJavaScript($"(() => {{ const v = [...document.querySelectorAll('video')].find(x => !x.paused && x.readyState > 1); if (v) v.currentTime = {target}; }})()", (_, _) => { });
                    return;
                }
                resuming = true;
                if (seconds == lastPosition && ended == lastEnded) return;
                lastPosition = seconds;
                lastEnded = ended;
                await playback.Progress(seconds, duration, ended);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ObjectDisposedException or IOException) { }
        });
    }

    private void CheckVideo()
    {
        browser?.EvaluateJavaScript("""
            (() => {
                const videos = [...document.querySelectorAll('video')];
                const video = videos.find(v => !v.paused && v.readyState > 1) || videos.find(v => v.readyState > 0) || videos[0];
                const url = video?.currentSrc || '';
                const path = url.split(/[?#]/, 1)[0];
                return JSON.stringify({ frames: document.querySelectorAll('iframe').length, videos: videos.length,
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
                $"Proveedor: {title}\nHost: {url.IdnHost}\nHTTP: {documentStatus?.ToString() ?? "sin respuesta"}\n" +
                $"Navegación: {navigationIssue ?? "sin error de documento"}\nSalida de audio iOS: {routes}\nVídeo: {media}";
            Report("Diagnóstico copiado. Indica si en la tele hay imagen, sonido o ambos.");
        });
    }
}

internal sealed class ProviderWindowPolicy : WKUIDelegate
{
    public override WKWebView? CreateWebView(WKWebView webView, WKWebViewConfiguration configuration,
        WKNavigationAction navigationAction, WKWindowFeatures windowFeatures) => null;
}

internal sealed class ProviderNavigation(string host, Action<int> status, Action<string> report) : WKNavigationDelegate
{
    public override void DecidePolicy(WKWebView webView, WKNavigationAction action, Action<WKNavigationActionPolicy> decide)
    {
        var target = action.TargetFrame;
        var url = action.Request.Url;
        if (target is null)
        {
            decide(WKNavigationActionPolicy.Cancel);
            return;
        }
        if (target.MainFrame && (url?.Scheme != "https" || !string.Equals(url.Host, host, StringComparison.OrdinalIgnoreCase)))
        {
            report($"Se bloqueó una redirección de {host} a otro sitio.");
            decide(WKNavigationActionPolicy.Cancel);
            return;
        }
        decide(url?.Scheme is "https" or "about" or "blob" ? WKNavigationActionPolicy.Allow : WKNavigationActionPolicy.Cancel);
    }

    public override void DecidePolicy(WKWebView webView, WKNavigationResponse response, Action<WKNavigationResponsePolicy> decide)
    {
        if (response.IsForMainFrame && response.Response is NSHttpUrlResponse http)
        {
            status((int)http.StatusCode);
            if (http.StatusCode >= 400) report($"{host} respondió HTTP {http.StatusCode}.");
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
        if (host == "koddo.to")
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
