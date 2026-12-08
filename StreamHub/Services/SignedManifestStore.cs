using System.Net;
using System.Net.Http.Headers;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StreamHub.Services;

public sealed record UpdateRelease(string Platform, string Architecture, string Edition, string Channel,
    string Version, long Build, DateTimeOffset Published, string Notes, long Bytes, string Sha256,
    Uri? Download, string MinimumVersion, string? Instructions);

public sealed record RemoteServicePolicy(string Id, bool Enabled, int Priority, int TimeoutSeconds,
    string[] Platforms, string MinimumVersion, string Status, string? Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Endpoint = null);

internal static class RemoteServiceEndpoints
{
    internal const string TmdbApi = "https://api.themoviedb.org/3/";
    internal const string IntroDbSegments = "https://api.introdb.app/segments";
    internal const string SubDlSearch = "https://api.subdl.com/api/v1/subtitles";
    internal const string OpenSubtitlesSearch = "https://api.opensubtitles.com/api/v1/subtitles";

    internal static bool IsAllowed(string serviceId, string endpoint) => (serviceId, endpoint) switch
    {
        ("tmdb", TmdbApi) or ("introdb", IntroDbSegments) or ("subdl", SubDlSearch) or
            ("opensubtitles", OpenSubtitlesSearch) => true,
        _ => EmbedBase(serviceId, endpoint) is not null
    };

    internal static Uri? EmbedBase(string id, string? endpoint)
    {
        var domain = id switch
        {
            "rive" => "rivestream.app", "chillflix" => "chillflix.pw", "vidlink" => "vidlink.pro",
            "vidfast" => "vidfast.vc", "vidcore-org" => "vidcore.org", "vidnest" => "vidnest.fun",
            "vidsrc-sh" => "vidsrc.sh", "mapple" => "mapple.fun", "cinextream" => "cinextream.cc",
            "stellar" => "stellar.rip", "vidzee" => "vidzee.wtf", "vidbolt" => "vidbolt.xyz",
            "vidrock" => "vidrock.net", "vixsrc" => "vixsrc.to", _ => null
        };
        if (domain is null || endpoint is null ||
            !Regex.IsMatch(endpoint, @"\Ahttps://[a-z0-9.-]+(?::443)?(?:/[a-zA-Z0-9_-]+)*/?\z", RegexOptions.CultureInvariant) ||
            !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.HostNameType != UriHostNameType.Dns ||
            (uri.IdnHost != domain && !uri.IdnHost.EndsWith("." + domain, StringComparison.Ordinal)))
            return null;
        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
    }

    internal static bool IsSupportedPlatform(string platform) => platform is "windows" or "android" or "ios" or "web";
}

public sealed record RemoteManifest(int Schema, long Revision, string Edition, UpdateRelease[] Releases,
    RemoteServicePolicy[]? Services = null);

public static class RemoteServiceAvailability
{
    public static bool IsAvailable(RemoteServicePolicy? policy, string platform, Version installed,
        bool enabledByDefault, bool? userEnabled)
    {
        if (!(userEnabled ?? enabledByDefault)) return false;
        if (policy is null) return true;
        return policy.Enabled && policy.Status is "operational" or "degraded" &&
            policy.Platforms.Contains(platform, StringComparer.Ordinal) &&
            UpdateService.Comparable(Version.Parse(policy.MinimumVersion)) <= UpdateService.Comparable(installed);
    }
}

public sealed class UpdateService
{
    public static bool SameVersion(string? first, string? second) =>
        Version.TryParse(first, out var left) && Version.TryParse(second, out var right) &&
        Comparable(left) == Comparable(right);

    internal static Version Comparable(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));

    public static UpdateRelease? Find(RemoteManifest manifest, string platform, string architecture,
        string edition, string channel, Version installed, long build)
    {
        if (manifest.Edition != edition || !RemoteServiceEndpoints.IsSupportedPlatform(platform)) return null;
        installed = Comparable(installed);
        var requiresHigherBuild = platform == "android";
        return manifest.Releases.Where(release =>
                release.Platform == platform && (release.Architecture == architecture || release.Architecture == "universal") &&
                release.Edition == edition && release.Channel == channel &&
                (!requiresHigherBuild || release.Build > build) &&
                Comparable(Version.Parse(release.MinimumVersion)) <= installed)
            .Select(release => (Release: release, Version: Comparable(Version.Parse(release.Version))))
            .Where(item => item.Version > installed || item.Version == installed && item.Release.Build > build)
            .OrderByDescending(item => item.Version)
            .ThenByDescending(item => item.Release.Build)
            .ThenByDescending(item => item.Release.Architecture == architecture)
            .Select(item => item.Release)
            .FirstOrDefault();
    }
}

public enum ManifestCheckOutcome
{
    Pending, Updated, Unchanged, Offline, Invalid, PrivateAccess, ServerBusy, PrivateTokenMissing, PrivateTokenUnavailable
}

public sealed class SignedManifestStore(
    HttpClient http, Uri endpoint, string publicKeyPem, string edition, string cachePath,
    Func<Task<string?>>? readToken = null, string? legacyCachePath = null, bool webOnly = false)
{
    internal sealed record Envelope(byte[] Payload, byte[] Signature);
    internal sealed record Check(RemoteManifest Manifest, ManifestCheckOutcome Outcome, RetryConditionHeaderValue? RetryAfter = null);
    private sealed record Cached(Envelope Signed, string? ETag);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true
    };
    public static readonly RemoteManifest Fallback = new(1, 0, "", []);
    private readonly SemaphoreSlim gate = new(1);
    private RemoteManifest lastValid = Fallback;
    private byte[]? lastPayload;
    private const int Limit = 1024 * 1024;
    internal static string CachePath(string configurationDirectory, string edition) =>
        Path.Combine(configurationDirectory, $"remote-{edition}.json");

    internal static bool IsPrivateGitHubEndpoint(Uri endpoint, bool webOnly = false) =>
        endpoint.IsAbsoluteUri && endpoint.Scheme == "https" && endpoint.IsDefaultPort &&
        endpoint.IdnHost == "api.github.com" && endpoint.UserInfo.Length == 0 &&
        endpoint.Query.Length == 0 && endpoint.Fragment.Length == 0 &&
        Regex.IsMatch(endpoint.AbsolutePath, @"\A/repos/[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9_.-]+/contents/public/" +
            (webOnly ? @"web-manifest\.json\z" : @"manifest\.json\z"),
            RegexOptions.CultureInvariant);

    internal static bool ValidReadToken(string? value) =>
        value is { Length: > 11 and <= 256 } && value.StartsWith("github_pat_", StringComparison.Ordinal) &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    private RemoteManifest Validate(Envelope? envelope)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(publicKeyPem);
        if (envelope?.Payload is null || envelope.Signature is null ||
            !key.VerifyData(envelope.Payload, envelope.Signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence))
            throw new InvalidDataException("Firma de configuración inválida.");
        var manifest = JsonSerializer.Deserialize<RemoteManifest>(envelope.Payload, Json);
        if (manifest is not { Schema: 1, Revision: > 0, Releases: not null } || manifest.Edition != edition ||
            manifest.Releases.Any(release => release is null || !ValidRelease(release)) ||
            webOnly && manifest.Services is { Length: > 0 } ||
            manifest.Services is { } services &&
            (services.Any(service => service is null || !ValidService(service)) ||
             services.Select(service => service.Id).Distinct(StringComparer.Ordinal).Count() != services.Length))
            throw new InvalidDataException("Manifiesto inválido.");
        if (manifest.Releases.GroupBy(r => (r.Platform, r.Architecture, r.Channel,
                UpdateService.Comparable(Version.Parse(r.Version)), r.Build))
            .Any(group => group.Count() > 1))
            throw new InvalidDataException("Versiones duplicadas.");
        // Previous signed revisions can contain obsolete releases. Keep the compatible configuration.
        return manifest with
        {
            Releases = manifest.Releases.Where(release => RemoteServiceEndpoints.IsSupportedPlatform(release.Platform)).ToArray(),
            Services = manifest.Services?.Select(service => service with
            {
                Platforms = service.Platforms.Where(RemoteServiceEndpoints.IsSupportedPlatform).ToArray()
            }).ToArray()
        };
    }

    private static bool ValidService(RemoteServicePolicy service) =>
        service.Id is { Length: > 0 and <= 64 } &&
        Regex.IsMatch(service.Id, @"\A[a-z0-9][a-z0-9-]*\z", RegexOptions.CultureInvariant) &&
        service.Priority is >= 0 and <= 10000 &&
        service.TimeoutSeconds is >= 1 and <= 60 &&
        service.Platforms is { Length: > 0 } &&
        service.Platforms.All(IsPlatform) &&
        service.Platforms.Distinct(StringComparer.Ordinal).Count() == service.Platforms.Length &&
        Version.TryParse(service.MinimumVersion, out _) &&
        service.Status is "operational" or "degraded" or "unavailable" or "maintenance" or "retired" or "unverified" &&
        (service.Message is null or { Length: <= 500 }) &&
        (service.Endpoint is null || RemoteServiceEndpoints.IsAllowed(service.Id, service.Endpoint));

    private static bool IsPlatform(string platform) =>
        platform is "windows" or "android" or "ios" or "android-tv" or "fire-os" or "web";

    private bool ValidRelease(UpdateRelease release) =>
        release.Edition == edition &&
        IsPlatform(release.Platform) &&
        release.Architecture is "x64" or "arm64" or "arm" or "x86" or "universal" &&
        !string.IsNullOrWhiteSpace(release.Channel) && !string.IsNullOrWhiteSpace(release.Notes) &&
        Version.TryParse(release.Version, out var version) &&
        Version.TryParse(release.MinimumVersion, out var minimum) &&
        UpdateService.Comparable(minimum) <= UpdateService.Comparable(version) &&
        release.Build > 0 && release.Published != default &&
        (webOnly
            ? release is { Platform: "web", Architecture: "universal", Channel: "stable", Bytes: 0, Sha256: "", Download: null }
            : release.Bytes > 0 && release.Sha256 is { Length: 64 } && release.Sha256.All(Uri.IsHexDigit) &&
              UpdateDownloadLink.IsAllowed(release.Download));

    public async Task<RemoteManifest> RefreshAsync(CancellationToken cancellationToken = default) =>
        (await CheckAsync(cancellationToken)).Manifest;

    internal async Task<Check> CheckAsync(CancellationToken cancellationToken, Action<RemoteManifest>? cacheLoaded = null)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var current = lastValid;
            Cached? cached = null;
            if (await ReadCacheAsync(cachePath, cancellationToken) is { } candidate)
            {
                var (saved, validated) = candidate;
                if (validated.Revision > current.Revision ||
                    validated.Revision == current.Revision && saved.Signed.Payload.AsSpan().SequenceEqual(lastPayload))
                {
                    current = lastValid = validated;
                    lastPayload = saved.Signed.Payload;
                    cached = saved;
                }
            }
            if (legacyCachePath is not null && await ReadCacheAsync(legacyCachePath, cancellationToken) is { } legacy &&
                legacy.Manifest.Revision > current.Revision)
            {
                current = lastValid = legacy.Manifest;
                lastPayload = legacy.Cache.Signed.Payload;
                cached = null;
            }
            cacheLoaded?.Invoke(current);

            try
            {
                if (!endpoint.IsAbsoluteUri || endpoint.Scheme != "https" || !endpoint.IsDefaultPort ||
                    endpoint.UserInfo.Length != 0) return new(current, ManifestCheckOutcome.Invalid);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(8));
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                if (readToken is not null)
                {
                    if (edition != "personal" || !IsPrivateGitHubEndpoint(endpoint, webOnly)) return new(current, ManifestCheckOutcome.Invalid);
                    string? token;
                    try { token = await readToken().WaitAsync(deadline.Token); }
                    catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or
                        CryptographicException or NotSupportedException)
                    {
                        return new(current, ManifestCheckOutcome.PrivateTokenUnavailable);
                    }
                    if (!ValidReadToken(token)) return new(current, ManifestCheckOutcome.PrivateTokenMissing);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    request.Headers.Accept.ParseAdd("application/vnd.github.raw+json");
                    request.Headers.UserAgent.ParseAdd("StreamHub");
                    request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
                }
                if (EntityTagHeaderValue.TryParse(cached?.ETag, out var tag))
                    request.Headers.IfNoneMatch.Add(tag);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                if (response.RequestMessage?.RequestUri != endpoint) return new(current, ManifestCheckOutcome.Invalid);
                if (response.StatusCode == HttpStatusCode.NotModified)
                    return new(current, cached is null ? ManifestCheckOutcome.Invalid : ManifestCheckOutcome.Unchanged);
                var retry = response.Headers.RetryAfter;
                var githubLimit = readToken is not null &&
                    response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0");
                if (response.StatusCode == HttpStatusCode.TooManyRequests ||
                    response.StatusCode == HttpStatusCode.ServiceUnavailable && retry is not null ||
                    response.StatusCode == HttpStatusCode.Forbidden && readToken is not null && (retry is not null || githubLimit))
                {
                    if (retry is null && githubLimit && response.Headers.TryGetValues("X-RateLimit-Reset", out var reset) &&
                        long.TryParse(reset.FirstOrDefault(), out var seconds) && seconds is >= 0 and <= 253402300799)
                        retry = new RetryConditionHeaderValue(DateTimeOffset.FromUnixTimeSeconds(seconds));
                    return new(current, ManifestCheckOutcome.ServerBusy, retry);
                }
                if (readToken is not null && response.StatusCode is
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                    return new(current, ManifestCheckOutcome.PrivateAccess);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
                var buffer = new byte[Limit + 1];
                var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, deadline.Token);
                if (length > Limit) return new(current, ManifestCheckOutcome.Invalid);
                var signed = JsonSerializer.Deserialize<Envelope>(buffer.AsSpan(0, length), Json);
                if (signed is null) return new(current, ManifestCheckOutcome.Invalid);
                var update = Validate(signed);
                if (update.Revision < current.Revision) return new(current, ManifestCheckOutcome.Invalid);
                var unchanged = update.Revision == current.Revision;
                if (unchanged && !signed.Payload.AsSpan().SequenceEqual(lastPayload))
                    return new(current, ManifestCheckOutcome.Invalid);
                if (unchanged && cached is not null) return new(current, ManifestCheckOutcome.Unchanged);
                try
                {
                    var path = Path.GetFullPath(cachePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var writeLock = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    if (await ReadCacheAsync(cachePath, cancellationToken) is { } latest &&
                        latest.Manifest.Revision >= update.Revision)
                    {
                        lastValid = latest.Manifest;
                        lastPayload = latest.Cache.Signed.Payload;
                        var same = update.Revision == lastValid.Revision && signed.Payload.AsSpan().SequenceEqual(lastPayload);
                        return new(lastValid, same ? ManifestCheckOutcome.Unchanged : ManifestCheckOutcome.Invalid);
                    }
                    var temporary = path + "." + Guid.NewGuid().ToString("N");
                    try
                    {
                        await File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(
                            new Cached(signed, response.Headers.ETag?.ToString()), Json), cancellationToken);
                        File.Move(temporary, path, overwrite: true);
                    }
                    finally { File.Delete(temporary); }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                lastValid = update;
                lastPayload = signed.Payload;
                return new(update, unchanged ? ManifestCheckOutcome.Unchanged : ManifestCheckOutcome.Updated);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsRecoverable(ex))
            {
                return new(current, (ex is IOException or UnauthorizedAccessException) && ex is not InvalidDataException
                    ? ManifestCheckOutcome.Offline : ManifestCheckOutcome.Invalid);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
                ex is HttpRequestException or OperationCanceledException)
            { return new(current, ManifestCheckOutcome.Offline); }
        }
        finally { gate.Release(); }
    }

    private async Task<(Cached Cache, RemoteManifest Manifest)?> ReadCacheAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > Limit * 2) return null;
            var cached = JsonSerializer.Deserialize<Cached>(await File.ReadAllBytesAsync(path, cancellationToken), Json);
            return cached is null ? null : (cached, Validate(cached.Signed));
        }
        catch (Exception ex) when (IsRecoverable(ex)) { return null; }
    }

    private static bool IsRecoverable(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or CryptographicException or ArgumentException;
}
