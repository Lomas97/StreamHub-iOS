using Foundation;
using StreamHub.Mobile;
using UIKit;
using WebKit;

namespace StreamHub.iOS;

internal sealed class ProviderPlayer : IProviderPlayer
{
    public Task OpenAsync(Uri url, string title)
    {
        if (url is not { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 })
            throw new InvalidOperationException("Origen del reproductor no válido.");

        return MainThread.InvokeOnMainThreadAsync(() =>
        {
            var window = UIApplication.SharedApplication.ConnectedScenes.OfType<UIWindowScene>()
                .SelectMany(scene => scene.Windows).FirstOrDefault(item => item.IsKeyWindow);
            var parent = window?.RootViewController;
            if (parent is null || parent.PresentedViewController is not null)
                throw new InvalidOperationException("La ventana del reproductor no está disponible.");
            parent.PresentViewController(new ProviderView(url, title), true, null);
        });
    }
}

internal sealed class ProviderView(Uri url, string title) : UIViewController
{
    private WKWebView? browser;
    private ProviderNavigation? navigation;
    private UILabel? status;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        var root = View!;
        root.BackgroundColor = UIColor.Black;
        var close = UIButton.FromType(UIButtonType.System);
        close.SetTitle("Volver a StreamHub", UIControlState.Normal);
        close.TouchUpInside += (_, _) => DismissViewController(true, null);
        var heading = new UILabel { Text = title, TextColor = UIColor.White, TextAlignment = UITextAlignment.Right };
        var controls = new UIStackView(new UIView[] { close, heading }) { Distribution = UIStackViewDistribution.Fill, Spacing = 12 };
        status = new UILabel { TextColor = UIColor.White, Lines = 0, TextAlignment = UITextAlignment.Center, Hidden = true };
        // This browser has no Blazor script bridge and shares no website data with the application's WebView.
        using var config = new WKWebViewConfiguration
        {
            WebsiteDataStore = WKWebsiteDataStore.NonPersistentDataStore,
            AllowsInlineMediaPlayback = true,
            AllowsAirPlayForMediaPlayback = true
        };
        browser = new WKWebView(CoreGraphics.CGRect.Empty, config) { BackgroundColor = UIColor.Black };
        navigation = new ProviderNavigation(url.IdnHost, Report);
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
}

internal sealed class ProviderNavigation(string host, Action<string> report) : WKNavigationDelegate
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
        if (response.ForMainFrame && response.Response is NSHttpUrlResponse { StatusCode: >= 400 } http)
            report($"{host} respondió HTTP {http.StatusCode}.");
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
