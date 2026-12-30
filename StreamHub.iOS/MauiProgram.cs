using Microsoft.AspNetCore.Components.WebView.Maui;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific;
using Microsoft.Maui.LifecycleEvents;
using StreamHub.Mobile;
using StreamHub.Services;
using Foundation;
using WebKit;

namespace StreamHub.iOS;

internal static class MauiProgram
{
    public static MauiApp Create()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.Services.AddMauiBlazorWebView();
#if FRIENDS_EDITION
        const string edition = "friends";
        builder.Services.AddSingleton(new PersonalSeed(null));
#else
        const string edition = "personal";
        var bundle = NSBundle.MainBundle.BundlePath;
        builder.Services.AddSingleton(new PersonalSeed(Path.Combine(bundle, "streamhub-personal.seed"),
            Path.Combine(bundle, "streamhub-credentials.seed")));
#endif
        builder.Services.AddLocalStreamHub(builder.Configuration, FileSystem.AppDataDirectory,
            edition, "ios", Microsoft.Maui.ApplicationModel.AppInfo.Current.Version,
            Microsoft.Maui.ApplicationModel.AppInfo.Current.BuildString, typeof(MauiProgram).Assembly,
            uri => Microsoft.Maui.ApplicationModel.Launcher.Default.TryOpenAsync(uri));
        TmdbDefaultToken.UseFile(Path.Combine(NSBundle.MainBundle.BundlePath, TmdbDefaultToken.FileName));
        var hdfullAccount = Path.Combine(NSBundle.MainBundle.BundlePath, "streamhub-hdfull-default.json");
        if (File.Exists(hdfullAccount))
        {
            var options = new HDFullOptions();
            options.LoadDefaultAccount(hdfullAccount);
            builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(options));
        }
        builder.Services.AddSingleton<IDeviceSecrets, KeychainSecrets>();
        builder.Services.AddSingleton<IProviderPlayer, ProviderPlayer>();
        builder.Services.AddSingleton<IAudioDecoder, AudioDecoder>();
        builder.Services.AddSingleton<IPairingScanner, PairingScanner>();
        builder.Services.AddSingleton<IProfilePhotoPicker, ProfilePhotoPicker>();
        builder.Services.AddSingleton<IHomeWidget, IosHomeShortcuts>();
        // Prueba en el simulador (GitHub, xcrun simctl launch con SIMCTL_CHILD_STREAMHUB_PRUEBA=movie:ID:play): abre ese título,
        // empieza a reproducir y escribe en la consola lo que hace el visor y el intermediario. Fuera del simulador no existe.
        if (NSProcessInfo.ProcessInfo.Environment["STREAMHUB_PRUEBA"]?.ToString() is { Length: > 0 } test)
        {
            HomeLaunch.AutoPlay = true;
            HomeLaunch.Server = NSProcessInfo.ProcessInfo.Environment["STREAMHUB_PRUEBA_SERVIDOR"]?.ToString();
            var log = new StreamWriter(Path.Combine(FileSystem.AppDataDirectory, "prueba.log"), true) { AutoFlush = true };
            Console.SetOut(log);
            HomeLaunch.Request(test);
            MediaRelay.Log = message => Console.WriteLine("[StreamHub] intermediario: " + message);
        }
        builder.ConfigureLifecycleEvents(events => events.AddiOS(ios => ios.PerformActionForShortcutItem(
            (application, shortcutItem, completionHandler) => completionHandler(IosHomeShortcuts.Open(shortcutItem)))));
        return builder.Build();
    }
}

internal sealed class KeychainSecrets : IDeviceSecrets
{
    public Task<string?> ReadAsync(string key) => SecureStorage.Default.GetAsync(key);

    public Task WriteAsync(string key, string value)
    {
        if (value.Length > 0) return SecureStorage.Default.SetAsync(key, value);
        SecureStorage.Default.Remove(key);
        return Task.CompletedTask;
    }
}

internal sealed class App(RemoteConfiguration remote) : Microsoft.Maui.Controls.Application
{
    private PlayerNavigationDelegate? playerNavigation;

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var browser = new BlazorWebView { HostPage = "wwwroot/index.html" };
        browser.RootComponents.Add(new RootComponent { Selector = "#app", ComponentType = typeof(Main) });
        browser.BlazorWebViewInitializing += (_, args) =>
        {
            args.Configuration.AllowsInlineMediaPlayback = true;
            args.Configuration.AllowsAirPlayForMediaPlayback = true;
        };
        browser.BlazorWebViewInitialized += (_, args) =>
        {
            // MAUI installs its delegate after the initialized callback.
            var webView = args.WebView;
            if (OperatingSystem.IsIOSVersionAtLeast(16, 4)) webView.Inspectable = true;
            browser.Dispatcher.Dispatch(() =>
            {
                if (webView.NavigationDelegate is not WKNavigationDelegate original) return;
                playerNavigation = new PlayerNavigationDelegate(original);
                webView.NavigationDelegate = playerNavigation;
            });
        };
        var page = new ContentPage { Content = browser };
        page.On<Microsoft.Maui.Controls.PlatformConfiguration.iOS>().SetUseSafeArea(true);
        var window = new Window(page);
        window.Activated += (_, _) => _ = remote.RefreshOnActivationAsync(CancellationToken.None);
        return window;
    }
}

internal sealed class PlayerNavigationDelegate(WKNavigationDelegate original) : WKNavigationDelegate
{
    public override void DecidePolicy(WKWebView webView, WKNavigationAction action, Action<WKNavigationActionPolicy> decide)
    {
        var target = action.TargetFrame;
        var scheme = action.Request.Url?.Scheme;
        if (target is { MainFrame: true } && scheme == "app")
        {
            original.DecidePolicy(webView, action, decide);
            return;
        }
        // Keep playback frames in StreamHub and discard popups and external top-level navigations.
        decide(target is { MainFrame: false } && scheme is "https" or "about" or "blob"
            ? WKNavigationActionPolicy.Allow : WKNavigationActionPolicy.Cancel);
    }

    public override void DidStartProvisionalNavigation(WKWebView view, WKNavigation navigation) =>
        original.DidStartProvisionalNavigation(view, navigation);
    public override void DidReceiveServerRedirectForProvisionalNavigation(WKWebView view, WKNavigation navigation) =>
        original.DidReceiveServerRedirectForProvisionalNavigation(view, navigation);
    public override void DidCommitNavigation(WKWebView view, WKNavigation navigation) =>
        original.DidCommitNavigation(view, navigation);
    public override void DidFinishNavigation(WKWebView view, WKNavigation navigation) =>
        original.DidFinishNavigation(view, navigation);
    public override void DidFailNavigation(WKWebView view, WKNavigation navigation, NSError error) =>
        original.DidFailNavigation(view, navigation, error);
    public override void DidFailProvisionalNavigation(WKWebView view, WKNavigation navigation, NSError error) =>
        original.DidFailProvisionalNavigation(view, navigation, error);
}
