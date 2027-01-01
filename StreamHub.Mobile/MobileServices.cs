using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StreamHub.Services;

namespace StreamHub.Mobile;

public interface IProviderPlayer
{
    Task OpenAsync(Uri url, string title, ProviderPlayback? playback = null);
    Task OpenNativeAsync(Uri url, double seconds);
    Task OpenNativeWithProgressAsync(PlaybackSource source, string title, double seconds, ProviderPlayback playback) =>
        OpenNativeAsync(source.Url ?? throw new InvalidOperationException("La fuente no tiene una URL directa."), seconds);
    bool CanOpenNative(PlaybackSource source) => source.Mode == PlaybackMode.Direct;
    bool AdvertisesEmbeddedCast => true;
    /// <summary>Android: botón «Chromecast» que abre el visor y manda la película a la tele (no la pantalla).</summary>
    bool SupportsCast => false;
    /// <summary>Android: el visor coge el vídeo que pide el servidor y lo pasa al reproductor de StreamHub (como el PC).</summary>
    bool SupportsOwnPlayer => false;
    string CastPlatform => "AirPlay";
    string NativeActionTitle => "AirPlay nativo";
    string AppDescription => "StreamHub 2.8.2 para iPhone";
    void SelectionFeedback() { }
    /// <summary>Pantalla completa del reproductor de StreamHub: horizontal y sin barras del sistema (Android).</summary>
    void SetImmersive(bool on) { }
}

public sealed record ProviderPlayback(double ResumeSeconds, Func<double, double, bool, Task> Progress,
    Func<string, Task>? Rejected = null, string? Title = null, bool HasEpisodes = false,
    Func<string, Task>? OpenPanel = null, IReadOnlyList<string>? Sources = null, int CurrentSource = -1,
    Func<int, Task>? SwitchSource = null, Func<Task>? AutoNext = null,
    Func<double, double, ViewerShortcut?>? Shortcut = null, bool CastOnOpen = false,
    Func<OwnPlayerVideo, Task>? OwnPlayer = null, string? Skin = null);

/// <summary>Vídeo del servidor para el reproductor de StreamHub: Local (intermediario del móvil) y el original con su Referer
/// (para que el PC vinculado escuche la voz y sincronice los subtítulos).</summary>
public sealed record OwnPlayerVideo(Uri Local, bool Hls, double Seconds, Uri Original, string? Referer, double Duration = 0);

/// <summary>Botón del visor nativo según el momento del vídeo: «Saltar intro» (salta a SeekTo) o «Siguiente
/// episodio» (cierra el visor y ejecuta Run).</summary>
public sealed record ViewerShortcut(string Label, double? SeekTo = null, Func<Task>? Run = null);

public static class MobileServices
{
    internal const string TmdbKey = "Tmdb:ApiToken";
    internal const string TmdbOwnToken = "Tmdb:UseOwnToken";
    internal const string SubDlKey = "SubDL:ApiKey";
    internal const string OpenKey = "OpenSubtitles:ApiKey";
    internal const string OpenToken = "OpenSubtitles:Token";
    internal const string PersonalManifestToken = "StreamHub:PersonalManifestReadToken";
    internal static readonly string[] Keys = [TmdbKey, SubDlKey, OpenKey, OpenToken, "OpenSubtitles:Username", "OpenSubtitles:Password"];

    public static void AddLocalStreamHub(this IServiceCollection services, IConfiguration configuration,
        string dataDirectory, string edition, string platform, Version installedVersion,
        string buildString, Assembly hostAssembly, Func<Uri, Task<bool>> openDownload)
    {
        var metadata = hostAssembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToArray();
        var endpoint = metadata.FirstOrDefault(entry => entry.Key == "StreamHubManifestUrl")?.Value;
        var key = metadata.FirstOrDefault(entry => entry.Key == "StreamHubPublicKeyBase64")?.Value;
        if (endpoint is not null && key is not null)
        {
            try
            {
                var pem = Encoding.UTF8.GetString(Convert.FromBase64String(key));
                configuration[$"RemoteConfiguration:{edition}:PublicKeyPem"] = pem;
                configuration[$"RemoteConfiguration:{edition}:ManifestUrl"] = endpoint;
            }
            catch (FormatException) { }
        }
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton(openDownload);
        // DNS seguro por dispositivo (operadoras que cortan HDFull): elección guardada aquí y detección en segundo plano.
        SecureDns.SettingsPath = Path.Combine(dataDirectory, "dns-seguro.txt");
        SecureDns.Start();
        services.AddSingleton(new LocalState(dataDirectory));
        services.AddSingleton(sp => new RemoteConfiguration(configuration, dataDirectory, edition, platform, installedVersion,
            long.TryParse(buildString, out var build) ? build : 0,
            privateReadToken: () => sp.GetRequiredService<IDeviceSecrets>().ReadAsync(PersonalManifestToken)));
        services.AddMemoryCache();
        services.AddSingleton(Options.Create(new TmdbOptions()));
        services.AddSingleton(new TmdbRequests(CancellationToken.None));
        services.AddTransient<CatalogAuthorization>();
        services.AddHttpClient<ITmdbClient, TmdbClient>(client =>
        {
            client.BaseAddress = new Uri(RemoteServiceEndpoints.TmdbApi);
            client.Timeout = TimeSpan.FromSeconds(12);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<CatalogAuthorization>().RemoveAllLoggers();
        services.AddHttpClient<KoddoSource>(client => client.Timeout = TimeSpan.FromSeconds(12))
            .ConfigurePrimaryHttpMessageHandler(() => CuevanaHttpTransport.CreateFor("koddo.to", useSecureDns: true))
            .RemoveAllLoggers();
        services.AddTransient<IMediaSourceProvider>(sp => sp.GetRequiredService<KoddoSource>());
        services.AddSingleton<Microsoft.Extensions.Options.IOptions<HDFullOptions>>(sp =>
        {
            var options = new HDFullOptions();
            options.LoadDefaultAccount(Path.Combine(AppContext.BaseDirectory, "streamhub-hdfull-default.json"));
            return Options.Create(options);
        });
        services.AddHttpClient("HDFullDomains", c => c.Timeout = TimeSpan.FromSeconds(12))
            .ConfigurePrimaryHttpMessageHandler(CuevanaHttpTransport.CreateDirectory).RemoveAllLoggers();
        services.AddSingleton<IHDFullDomainProvider, HDFullDomainProvider>();
        services.AddSingleton<PhoneProfile>();
        services.AddSingleton<PhoneHDFullStore>();
        services.AddSingleton<IHDFullClient, HDFullClient>();
        services.AddTransient<IMediaSourceProvider, HDFullMediaSource>();
        services.AddTransient<IMediaSourceProvider, VidRiftSource>();
        services.AddTransient<IMediaSourceProvider, ChillflixSource>();
        services.AddTransient<IMediaSourceProvider, VivariumPageSource>();
        services.AddTransient<IMediaSourceProvider, SoloLatinoPageSource>();
        services.AddHttpClient<LaMovieSource>(client => client.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(() => CuevanaHttpTransport.CreateFor(LaMovieSource.ApiHost))
            .RemoveAllLoggers();
        services.AddTransient<IMediaSourceProvider>(sp => sp.GetRequiredService<LaMovieSource>());
        services.AddHttpClient<JkAnimePageSource>(client => client.Timeout = TimeSpan.FromSeconds(7))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddTransient<IMediaSourceProvider>(sp => sp.GetRequiredService<JkAnimePageSource>());
        foreach (var definition in DocumentedPlayerRoutes.WatchPages)
            services.AddTransient<IMediaSourceProvider>(_ => new WatchPageSource(definition));
        services.AddSingleton<CuevanaServerOptions>();
        services.AddSingleton(new ServerHealth(Path.Combine(dataDirectory, "server-health.json")));
        services.AddHttpClient<CuevanaPageSource>(client => client.Timeout = TimeSpan.FromSeconds(8))
            .ConfigurePrimaryHttpMessageHandler(CuevanaHttpTransport.Create)
            .RemoveAllLoggers();
        services.AddTransient<IMediaSourceProvider>(sp => sp.GetRequiredService<CuevanaPageSource>());
        services.AddTransient<IMediaSourceProvider>(sp => new VidLinkEmbedSource(remote: sp.GetRequiredService<RemoteConfiguration>()));
        foreach (var definition in DirectoryEmbedSource.All.Concat([DirectoryEmbedSource.Viduki, DirectoryEmbedSource.FrameXTv]))
            services.AddTransient<IMediaSourceProvider>(sp => new DirectoryEmbedSource(definition, false, sp.GetRequiredService<RemoteConfiguration>()));
        services.AddTransient<MobileSources>();
        services.AddSingleton<SubDlClient>();
        services.AddSingleton<OpenSubtitlesClient>();
        // Catálogo de subtítulos de Koddo (el de su reproductor), el primero que se mira.
        services.AddSingleton<KoddoSourceAccess>();
        services.AddSingleton<KoddoSubtitles>();
        services.AddHttpClient<IntroDbClient>(client => client.Timeout = TimeSpan.FromSeconds(5))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        services.AddHttpClient<MobileLibrarySync>(client => client.Timeout = TimeSpan.FromSeconds(8))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
        foreach (var host in new[] { SubDlClient.SearchHost, SubDlClient.DownloadHost, OpenSubtitlesClient.ApiHost, OpenSubtitlesClient.FileHost }.Concat(KoddoSubtitles.Hosts))
            services.AddHttpClient(host, client => client.Timeout = TimeSpan.FromSeconds(8))
                .ConfigurePrimaryHttpMessageHandler(() => CuevanaHttpTransport.CreateFor(host)).RemoveAllLoggers();
    }

    private sealed class CatalogAuthorization(IConfiguration configuration) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri?.IdnHost == "api.themoviedb.org" && configuration[TmdbKey] is { Length: > 0 } token)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return base.SendAsync(request, ct);
        }
    }
}

internal sealed class MobileSources(IEnumerable<IMediaSourceProvider> providers, RemoteConfiguration remote, ITmdbClient tmdb, LocalState state, PhoneHDFullStore accounts, Microsoft.Extensions.Options.IOptions<HDFullOptions> hdfullOptions)
{
    public IEnumerable<IMediaSourceProvider> Optional => providers.Where(provider => !provider.EnabledByDefault);

    public IEnumerable<IMediaSourceProvider> Enabled(IReadOnlySet<string>? extra, IReadOnlyList<LocalProviderChoice>? choices) =>
        providers.Where(provider => remote.IsAvailable(remote.For(provider.Id),
            provider.EnabledByDefault || extra?.Contains(provider.Id) == true,
            choices?.FirstOrDefault(choice => choice.Id == provider.Id)?.Enabled));

    public async Task<(PlaybackSource[] Sources, string[] Failures)> ResolveAsync(
        SourceQuery query, SourceEpisode? episode, IReadOnlySet<string>? extra,
        IReadOnlyList<LocalProviderChoice>? choices, CancellationToken ct)
    {
        var order = (choices ?? []).Select((choice, index) => (choice, index)).DistinctBy(item => item.choice.Id)
            .ToDictionary(item => item.choice.Id);
        var enabled = Enabled(extra, choices)
            .Where(item => item.Supports(query.MediaType))
            .OrderBy(item => order.TryGetValue(item.Id, out var entry) ? entry.index : int.MaxValue)
            .ThenBy(item => remote.For(item.Id)?.Priority ?? int.MaxValue)
            .ToArray();
        var localizedQuery = enabled.Any(provider => provider.SearchesByTitle)
            ? CatalogPlaybackTitles.ResolveAsync(tmdb, query, ct) : Task.FromResult(query);
        var result = await Task.WhenAll(enabled.Select(async item =>
            {
                try
                {
                    if (item.Id == "hdfull" && !hdfullOptions.Value.HasDefaultAccount &&
                        (await accounts.ReadAsync(state.Profile.Id, ct))?.ProtectedCookies is null)
                        return (Sources: Array.Empty<PlaybackSource>(), Failure: (string?)null);
                    var sourceQuery = item.SearchesByTitle ? await localizedQuery : query;
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    if (item.Id == "hdfull") deadline.CancelAfter(TimeSpan.FromSeconds(20));
                    if (remote.For(item.Id) is { } policy)
                        deadline.CancelAfter(TimeSpan.FromSeconds(policy.TimeoutSeconds));
                    var matches = await item.SearchAsync(sourceQuery, deadline.Token);
                    foreach (var match in matches)
                    {
                        var sources = (await item.GetPlaybackAsync(match, episode, deadline.Token)).Options
                            .Where(source => source.Mode != PlaybackMode.Unavailable &&
                                source.Url is { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 })
                            .Select(source => item.Id != "hdfull" ? source : source with
                            {
                                SourceId = item.Id,
                                LanguageCode = HDFullPlaybackSelection.Classify(source.Audio, source.Subtitles) switch
                                {
                                    "castellano" => "es-ES", "latino" => "es-MX", "vose" => "en-US", _ => null
                                }
                            }).ToArray();
                        if (sources.Length > 0) return (Sources: sources, Failure: (string?)null);
                    }
                    return (Sources: Array.Empty<PlaybackSource>(), Failure: (string?)null);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (StreamHub.Models.HDFullException ex)
                {
                    var explanation = ex.Failure switch
                    {
                        StreamHub.Models.HDFullFailure.Http or StreamHub.Models.HDFullFailure.Cloudflare => ex.Message,
                        StreamHub.Models.HDFullFailure.SessionExpired or StreamHub.Models.HDFullFailure.Session =>
                            "Sesión caducada. Vuelve a vincular la cuenta en Ajustes.",
                        _ => $"No se pudo obtener la ficha ({ex.Failure})."
                    };
                    return (Sources: Array.Empty<PlaybackSource>(), Failure: "HDFull · " + explanation);
                }
                catch (Exception ex) when (ex is HttpRequestException or CuevanaRequestException or OperationCanceledException or System.Text.Json.JsonException or IOException)
                {
                    return (Sources: Array.Empty<PlaybackSource>(), Failure: item.Name);
                }
            }));
        return (result.SelectMany(batch => batch.Sources).DistinctBy(option => option.Url).ToArray(),
            result.Select(batch => batch.Failure).OfType<string>().ToArray());
    }
}
