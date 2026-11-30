using System.Net.Http.Headers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StreamHub.Services;

namespace StreamHub.Mobile;

public interface IProviderPlayer
{
    Task OpenAsync(Uri url, string title, ProviderPlayback? playback = null);
    Task OpenNativeAsync(Uri url, double seconds);
    void SelectionFeedback() { }
}

public sealed record ProviderPlayback(double ResumeSeconds, Func<double, double, bool, Task> Progress);

public static class MobileServices
{
    internal const string TmdbKey = "Tmdb:ApiToken";
    internal const string SubDlKey = "SubDL:ApiKey";
    internal const string OpenKey = "OpenSubtitles:ApiKey";
    internal const string OpenToken = "OpenSubtitles:Token";
    internal static readonly string[] Keys = [TmdbKey, SubDlKey, OpenKey, OpenToken, "OpenSubtitles:Username", "OpenSubtitles:Password"];

    public static void AddLocalStreamHub(this IServiceCollection services, IConfiguration configuration, string dataDirectory)
    {
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton(new LocalState(dataDirectory));
        services.AddMemoryCache();
        services.AddSingleton(Options.Create(new TmdbOptions()));
        services.AddSingleton(new TmdbRequests(CancellationToken.None));
        services.AddTransient<CatalogAuthorization>();
        services.AddHttpClient<ITmdbClient, TmdbClient>(client =>
        {
            client.BaseAddress = new Uri("https://api.themoviedb.org/3/");
            client.Timeout = TimeSpan.FromSeconds(12);
        }).AddHttpMessageHandler<CatalogAuthorization>().RemoveAllLoggers();
        services.AddHttpClient<KoddoSource>(client => client.Timeout = TimeSpan.FromSeconds(8))
            .ConfigurePrimaryHttpMessageHandler(() => CuevanaHttpTransport.CreateFor("koddo.to", useSecureDns: true))
            .RemoveAllLoggers();
        services.AddTransient<IMediaSourceProvider>(sp => sp.GetRequiredService<KoddoSource>());
        services.AddTransient<IMediaSourceProvider, VidRiftSource>();
        services.AddTransient<IMediaSourceProvider, RiveSource>();
        services.AddTransient<IMediaSourceProvider, ChillflixSource>();
        services.AddTransient<IMediaSourceProvider>(_ => new VidLinkEmbedSource());
        foreach (var definition in DirectoryEmbedSource.All)
            services.AddTransient<IMediaSourceProvider>(_ => new DirectoryEmbedSource(definition, false));
        services.AddTransient<MobileSources>();
        services.AddSingleton<SubDlClient>();
        services.AddSingleton<OpenSubtitlesClient>();
        services.AddHttpClient<IntroDbClient>(client => client.Timeout = TimeSpan.FromSeconds(5)).RemoveAllLoggers();
        services.AddHttpClient<MobileLibrarySync>(client => client.Timeout = TimeSpan.FromSeconds(8))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
        foreach (var host in new[] { SubDlClient.SearchHost, SubDlClient.DownloadHost, OpenSubtitlesClient.ApiHost, OpenSubtitlesClient.FileHost })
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

internal sealed class MobileSources(IEnumerable<IMediaSourceProvider> providers)
{
    public IEnumerable<IMediaSourceProvider> Optional => providers.Where(provider => !provider.EnabledByDefault);

    public IEnumerable<IMediaSourceProvider> Enabled(IReadOnlySet<string>? extra, IReadOnlyList<LocalProviderChoice>? choices) =>
        providers.Where(provider => choices?.FirstOrDefault(choice => choice.Id == provider.Id)?.Enabled
            ?? (provider.EnabledByDefault || extra?.Contains(provider.Id) == true));

    public async Task<(PlaybackSource[] Sources, string[] Failures)> ResolveAsync(
        SourceQuery query, SourceEpisode? episode, IReadOnlySet<string>? extra,
        IReadOnlyList<LocalProviderChoice>? choices, CancellationToken ct)
    {
        var order = (choices ?? []).Select((choice, index) => (choice, index)).DistinctBy(item => item.choice.Id)
            .ToDictionary(item => item.choice.Id);
        var result = await Task.WhenAll(Enabled(extra, choices)
            .Where(item => item.Supports(query.MediaType))
            .OrderBy(item => order.TryGetValue(item.Id, out var entry) ? entry.index : int.MaxValue)
            .Select(async item =>
            {
                try
                {
                    var matches = await item.SearchAsync(query, ct);
                    foreach (var match in matches)
                    {
                        var sources = (await item.GetPlaybackAsync(match, episode, ct)).Options
                            .Where(source => source.Mode != PlaybackMode.Unavailable &&
                                source.Url is { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 }).ToArray();
                        if (sources.Length > 0) return (Sources: sources, Failure: (string?)null);
                    }
                    return (Sources: Array.Empty<PlaybackSource>(), Failure: (string?)null);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or IOException)
                {
                    return (Sources: Array.Empty<PlaybackSource>(), Failure: item.Name);
                }
            }));
        return (result.SelectMany(batch => batch.Sources).DistinctBy(option => option.Url).ToArray(),
            result.Select(batch => batch.Failure).OfType<string>().ToArray());
    }
}
