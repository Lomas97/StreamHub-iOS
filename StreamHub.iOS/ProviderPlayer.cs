using Foundation;
using AVFoundation;
using AVKit;
using CoreMedia;
using StreamHub.Mobile;
using UIKit;
using WebKit;

namespace StreamHub.iOS;

internal sealed class ProviderPlayer : IProviderPlayer
{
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

    public Task OpenAsync(Uri url, string title)
    {
        VerifyUrl(url);
        return MainThread.InvokeOnMainThreadAsync(() =>
        {
            CurrentWindow().PresentViewController(new ProviderView(url, title), true, null);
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

internal sealed class ProviderView(Uri url, string title) : UIViewController
{
    private WKWebView? browser;
    private ProviderNavigation? navigation;
    private UILabel? status;
    private int? documentStatus;
    private string? navigationIssue;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        var root = View!;
        root.BackgroundColor = UIColor.Black;
        var close = UIButton.FromType(UIButtonType.System);
        close.SetTitle("Volver", UIControlState.Normal);
        close.TouchUpInside += (_, _) => DismissViewController(true, null);
        var heading = new UILabel { Text = title, TextColor = UIColor.White, TextAlignment = UITextAlignment.Right };
        var controls = new UIStackView(new UIView[] { close, heading }) { Distribution = UIStackViewDistribution.Fill, Spacing = 12 };
        var check = UIButton.FromType(UIButtonType.System);
        check.SetTitle("Copiar AirPlay", UIControlState.Normal);
        check.TouchUpInside += (_, _) => CheckVideo();
        controls.AddArrangedSubview(check);
        status = new UILabel { TextColor = UIColor.White, Lines = 0, TextAlignment = UITextAlignment.Center, Hidden = true };
        // This browser has no Blazor script bridge and shares no website data with the application's WebView.
        using var config = new WKWebViewConfiguration
        {
            WebsiteDataStore = WKWebsiteDataStore.NonPersistentDataStore,
            AllowsInlineMediaPlayback = true,
            AllowsAirPlayForMediaPlayback = true
        };
        browser = new WKWebView(CoreGraphics.CGRect.Empty, config) { BackgroundColor = UIColor.Black };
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
        using var address = new NSUrl(url.AbsoluteUri);
        using var request = new NSUrlRequest(address);
        browser.LoadRequest(request);
    }

    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);
        if (!IsBeingDismissed && PresentingViewController is not null) return;
        browser?.StopLoading();
        if (browser is not null) browser.NavigationDelegate = null;
        navigation?.Dispose();
        navigation = null;
    }

    private void Report(string text)
    {
        if (status is null) return;
        status.Text = text;
        status.Hidden = false;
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
        decide(WKNavigationResponsePolicy.Allow);
    }

    public override void DidFailProvisionalNavigation(WKWebView webView, WKNavigation navigation, NSError error)
        => ReportFailure(error);

    public override void DidFailNavigation(WKWebView webView, WKNavigation navigation, NSError error)
        => ReportFailure(error);

    private void ReportFailure(NSError error)
    {
        if (error.Code != -999) report($"{host} no cargó. WebKit: {error.Domain} ({error.Code}).");
    }
}
