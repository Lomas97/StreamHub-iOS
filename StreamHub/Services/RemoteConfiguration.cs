using Microsoft.Extensions.Configuration;
using System.Runtime.InteropServices;

namespace StreamHub.Services;

public sealed class RemoteConfiguration : IDisposable
{
    private readonly HttpClient? client;
    private readonly SignedManifestStore? store;
    private readonly SignedManifestStore? webStore;
    private readonly SemaphoreSlim gate = new(1);
    private readonly TaskCompletionSource initialServiceCache = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private RemoteManifest current = SignedManifestStore.Fallback;
    private RemoteManifest currentWeb = SignedManifestStore.Fallback;
    private long nextCheckTicks;
    private int offlineChecks;
    private readonly TimeProvider clock;
    private long lastCheck;
    private int lastOutcome;
    private int lastServiceOutcome;
    private int lastWebOutcome;
    public string Edition { get; }
    public string Platform { get; }
    public Version InstalledVersion { get; }
    public long InstalledBuild { get; }
    public string Channel { get; }
    public bool Configured => store is not null || webStore is not null;
    internal bool HasServiceManifestSource => store is not null;
    public bool UsesPrivateGitHub { get; }
    public DateTimeOffset? LastCheck
    {
        get
        {
            var seconds = Interlocked.Read(ref lastCheck);
            return seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
        }
    }
    public RemoteManifest Current => Volatile.Read(ref current);
    public long WebRevision => Volatile.Read(ref currentWeb).Revision;
    private RemoteManifest UpdateCatalog => webStore is null ? Current : Volatile.Read(ref currentWeb);
    public long UpdateCatalogRevision => UpdateCatalog.Revision;
    public DateTimeOffset NextCheck => new(Interlocked.Read(ref nextCheckTicks), TimeSpan.Zero);
    public ManifestCheckOutcome LastOutcome => (ManifestCheckOutcome)Volatile.Read(ref lastOutcome);
    internal ManifestCheckOutcome LastServiceOutcome => (ManifestCheckOutcome)Volatile.Read(ref lastServiceOutcome);
    internal ManifestCheckOutcome LastWebOutcome => (ManifestCheckOutcome)Volatile.Read(ref lastWebOutcome);
    public event Action? ManifestChanged;
    public event Action? CheckCompleted;
    public UpdateRelease? AvailableUpdate
    {
        get
        {
            var architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            return UpdateService.Find(UpdateCatalog, Platform, architecture, Edition, Channel, InstalledVersion, InstalledBuild);
        }
    }

    public RemoteConfiguration(IConfiguration configuration, string directory, string edition,
        string platform, Version installedVersion, long installedBuild = 0, string channel = "stable",
        Func<Task<string?>>? privateReadToken = null)
        : this(configuration, directory, edition, platform, installedVersion, installedBuild, channel, null, privateReadToken) { }

    internal RemoteConfiguration(IConfiguration configuration, string directory, string edition,
        string platform, Version installedVersion, long installedBuild, string channel, HttpMessageHandler? transport,
        Func<Task<string?>>? privateReadToken = null, TimeProvider? clock = null)
    {
        Platform = platform;
        Edition = edition;
        InstalledVersion = installedVersion;
        InstalledBuild = installedBuild;
        Channel = channel;
        this.clock = clock ?? TimeProvider.System;
        var section = configuration.GetSection($"RemoteConfiguration:{edition}");
        var endpoint = HttpsEndpoint(section["ManifestUrl"]);
        var webEndpoint = platform == "web" ? HttpsEndpoint(section["WebManifestUrl"]) : null;
        if (endpoint is null && webEndpoint is null || section["PublicKeyPem"] is not { Length: > 0 } key) return;

        client = new HttpClient(transport ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        var privateMain = edition == "personal" && endpoint is not null && SignedManifestStore.IsPrivateGitHubEndpoint(endpoint);
        var privateWeb = edition == "personal" && webEndpoint is not null && SignedManifestStore.IsPrivateGitHubEndpoint(webEndpoint, webOnly: true);
        UsesPrivateGitHub = privateMain || privateWeb;
        Func<Task<string?>> readToken = privateReadToken ??
            (() => Task.FromResult(Environment.GetEnvironmentVariable("STREAMHUB_PERSONAL_MANIFEST_READ_TOKEN")));
        if (endpoint is not null)
            store = new SignedManifestStore(client, endpoint, key, edition,
                SignedManifestStore.CachePath(directory, edition), privateMain ? readToken : null);
        if (webEndpoint is not null)
            webStore = new SignedManifestStore(client, webEndpoint, key, edition,
                Path.Combine(directory, $"remote-web-{edition}.json"), privateWeb ? readToken : null, webOnly: true);
    }

    private static Uri? HttpsEndpoint(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 ? uri : null;

    public Task RefreshAsync(CancellationToken cancellationToken, bool manual = false) =>
        RefreshCoreAsync(cancellationToken, manual, activated: false);

    public Task RefreshOnActivationAsync(CancellationToken cancellationToken) =>
        RefreshCoreAsync(cancellationToken, manual: false, activated: true);

    internal Task WaitForInitialServiceCacheAsync(CancellationToken cancellationToken) =>
        store is null ? Task.CompletedTask : initialServiceCache.Task.WaitAsync(cancellationToken);

    private async Task RefreshCoreAsync(CancellationToken cancellationToken, bool manual, bool activated)
    {
        if (!Configured || !await gate.WaitAsync(manual ? Timeout.Infinite : 0, cancellationToken)) return;
        try
        {
            var now = clock.GetUtcNow();
            var retryAfter = NextCheck;
            if (LastOutcome == ManifestCheckOutcome.ServerBusy && now < retryAfter) return;
            var refreshOnActivation = activated && LastOutcome is (ManifestCheckOutcome.Updated or ManifestCheckOutcome.Unchanged) &&
                LastCheck is { } last && now - last >= TimeSpan.FromMinutes(1);
            if (!manual && !refreshOnActivation && now < retryAfter) return;
            var mainCheck = store?.CheckAsync(cancellationToken, cached =>
            {
                if (cached.Revision > Current.Revision)
                {
                    Volatile.Write(ref current, cached);
                    initialServiceCache.TrySetResult();
                    ManifestChanged?.Invoke();
                }
                else initialServiceCache.TrySetResult();
            });
            var webCheck = webStore?.CheckAsync(cancellationToken, cached =>
            {
                if (cached.Revision <= WebRevision) return;
                Volatile.Write(ref currentWeb, cached);
                ManifestChanged?.Invoke();
            });
            var main = mainCheck is null ? null : await mainCheck;
            var web = webCheck is null ? null : await webCheck;
            var previous = (Current.Revision, WebRevision);
            if (main is not null) Volatile.Write(ref current, main.Manifest);
            if (web is not null) Volatile.Write(ref currentWeb, web.Manifest);
            var result = main ?? web!;
            if (web is not null && (web.Outcome == ManifestCheckOutcome.ServerBusy ||
                !IsFailure(result.Outcome) && web.Outcome != ManifestCheckOutcome.Unchanged))
                result = web;
            offlineChecks = result.Outcome == ManifestCheckOutcome.Offline ? Math.Min(5, offlineChecks + 1) : 0;
            var interval = offlineChecks == 0 ? 15 : Math.Min(15, 1 << (offlineChecks - 1));
            var checkedAt = clock.GetUtcNow();
            retryAfter = checkedAt.AddMinutes(interval);
            if (result.Outcome == ManifestCheckOutcome.ServerBusy)
            {
                var mainDeadline = ServerDeadline(main, checkedAt);
                var webDeadline = ServerDeadline(web, checkedAt);
                retryAfter = mainDeadline > webDeadline ? mainDeadline : webDeadline;
            }
            Interlocked.Exchange(ref nextCheckTicks, retryAfter.UtcTicks);
            Interlocked.Exchange(ref lastCheck, checkedAt.ToUnixTimeSeconds());
            Volatile.Write(ref lastServiceOutcome, (int)(main?.Outcome ?? ManifestCheckOutcome.Pending));
            Volatile.Write(ref lastWebOutcome, (int)(web?.Outcome ?? ManifestCheckOutcome.Pending));
            Volatile.Write(ref lastOutcome, (int)result.Outcome);
            if (previous != (Current.Revision, WebRevision)) ManifestChanged?.Invoke();
            CheckCompleted?.Invoke();
        }
        finally { gate.Release(); }
    }

    private static bool IsFailure(ManifestCheckOutcome outcome) =>
        outcome is not (ManifestCheckOutcome.Updated or ManifestCheckOutcome.Unchanged);

    private static DateTimeOffset ServerDeadline(SignedManifestStore.Check? result, DateTimeOffset checkedAt)
    {
        if (result?.Outcome != ManifestCheckOutcome.ServerBusy) return checkedAt;
        if (result.RetryAfter?.Delta is { } delay && delay > TimeSpan.Zero)
        {
            var remaining = DateTimeOffset.MaxValue - checkedAt;
            return checkedAt + (delay < remaining ? delay : remaining);
        }
        return result.RetryAfter?.Date is { } date && date > checkedAt ? date : checkedAt.AddMinutes(15);
    }

    public RemoteServicePolicy? For(string providerId) =>
        Current.Services?.FirstOrDefault(service => service.Id == providerId);

    internal Uri? EmbedBaseFor(string providerId) =>
        For(providerId) is { } policy && IsAvailable(policy, true, null)
            ? RemoteServiceEndpoints.EmbedBase(providerId, policy.Endpoint) : null;

    public bool IsAvailable(RemoteServicePolicy? policy, bool enabledByDefault, bool? userEnabled) =>
        RemoteServiceAvailability.IsAvailable(policy, Platform, InstalledVersion, enabledByDefault, userEnabled);

    public void Dispose() => client?.Dispose();
}
