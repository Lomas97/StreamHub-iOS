using Microsoft.AspNetCore.Components.WebView.Maui;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific;
using StreamHub.Mobile;
using Foundation;

namespace StreamHub.iOS;

internal static class MauiProgram
{
    public static MauiApp Create()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.Services.AddMauiBlazorWebView();
        builder.Services.AddLocalStreamHub(builder.Configuration, FileSystem.AppDataDirectory);
        var bundle = NSBundle.MainBundle.BundlePath;
        builder.Services.AddSingleton(new PersonalSeed(Path.Combine(bundle, "streamhub-personal.seed"),
            Path.Combine(bundle, "streamhub-credentials.seed")));
        builder.Services.AddSingleton<IDeviceSecrets, KeychainSecrets>();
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

internal sealed class App : Microsoft.Maui.Controls.Application
{
    protected override Window CreateWindow(IActivationState? activationState)
    {
        var browser = new BlazorWebView { HostPage = "wwwroot/index.html" };
        browser.RootComponents.Add(new RootComponent { Selector = "#app", ComponentType = typeof(Main) });
        browser.BlazorWebViewInitializing += (_, args) =>
        {
            args.Configuration.AllowsInlineMediaPlayback = true;
            args.Configuration.AllowsAirPlayForMediaPlayback = true;
        };
        var page = new ContentPage { Content = browser };
        page.On<Microsoft.Maui.Controls.PlatformConfiguration.iOS>().SetUseSafeArea(true);
        return new Window(page);
    }
}
