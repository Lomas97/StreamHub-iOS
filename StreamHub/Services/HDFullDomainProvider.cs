using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using StreamHub.Models;

namespace StreamHub.Services;

public sealed class HDFullDomainProvider(
    IHttpClientFactory clients,
    IOptions<HDFullOptions> options,
    ILogger<HDFullDomainProvider> logger) : IHDFullDomainProvider
{
    private static readonly Uri DomainsPage = new("https://www.dominioshdfull.com/");
    internal static readonly Uri Today = new("https://hdfull.today/");
    internal static readonly Uri One = new("https://www3.hdfull.one/");
    private static readonly Uri[] FallbackDomains =
    [
        One, new("https://hdfull.love/"),
        new("https://hdfull.org/")
    ];
    private static readonly Regex HostPattern = new(
        @"^(?:www[0-9]*\.)?hdfull\.[a-z]{2,}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private readonly SemaphoreSlim refreshLock = new(1, 1);
    private (IReadOnlyList<Uri> Domains, DateTimeOffset Expires) cache;

    public async Task<Uri> GetBaseUriAsync(CancellationToken cancellationToken = default) =>
        (await GetDomainsAsync(cancellationToken))[0];

    private DateTimeOffset retryAfter;
    private volatile Uri[] verified = [];

    public async Task<IReadOnlyList<Uri>> PublishedAsync(CancellationToken ct = default)
    {
        await RefreshAsync(ct);
        return verified;
    }

    public Task<IReadOnlyList<Uri>> GetDomainsAsync(CancellationToken cancellationToken = default) =>
        LoadAsync(false, cancellationToken);

    public Task<IReadOnlyList<Uri>> RefreshAsync(CancellationToken ct = default) => LoadAsync(true, ct);

    private async Task<IReadOnlyList<Uri>> LoadAsync(bool force, CancellationToken cancellationToken)
    {
        await refreshLock.WaitAsync(cancellationToken);
        try
        {
            if (DateTimeOffset.UtcNow < cache.Expires && (!force || DateTimeOffset.UtcNow < retryAfter))
                return cache.Domains;

            var published = new List<Uri>();
            var finalUrl = DomainsPage;
            int? status = null;
            try
            {
                using var client = clients.CreateClient("HDFullDomains");
                using var response = await client.GetAsync(DomainsPage, cancellationToken);
                finalUrl = response.RequestMessage?.RequestUri ?? DomainsPage;
                status = (int)response.StatusCode;
                if (HDFullChallenge.HasHeader(response))
                    throw new HDFullException(HDFullFailure.Cloudflare, "Cabecera cf-mitigated");
                var html = await response.Content.ReadAsStringAsync(cancellationToken);
                if (HDFullChallenge.HasMarkup(html))
                    throw new HDFullException(HDFullFailure.Cloudflare, "HTML de verificación de Cloudflare");
                response.EnsureSuccessStatusCode();
                published.AddRange(HDFullHtml.Tags(html, "a")
                    .Select(tag => tag.GetValueOrDefault("href"))
                    .Select(value => Uri.TryCreate(finalUrl, value, out var uri) && IsCatalogueOrigin(uri) ? Root(uri) : null)
                    .OfType<Uri>());
                if (published.Count == 0)
                    throw new HDFullException(HDFullFailure.Parse, "El directorio no publicó enlaces de catálogo reconocibles.");
            }
            catch (Exception ex) when (
                ex is HDFullException or HttpRequestException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "HDFull: fallo al actualizar dominios, URL final {FinalUrl}, HTTP {HttpStatus}: {Reason}",
                    finalUrl.GetLeftPart(UriPartial.Path), status?.ToString() ?? "sin respuesta", ex.Message);
            }

            if (finalUrl is not { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0,
                IdnHost: "dominioshdfull.com" or "www.dominioshdfull.com" }) published.Clear();
            verified = published.Distinct().ToArray();
            var discovered = published.Count > 0;
            if (!discovered && cache.Domains is not null)
                published.AddRange(cache.Domains);

            if (Uri.TryCreate(options.Value.BaseUrl, UriKind.Absolute, out var configured) && IsCatalogueOrigin(configured))
                published.Add(Root(configured));
            else
                logger.LogWarning("HDFull: BaseUrl no es un origen HTTPS de catálogo válido");

            if (!discovered)
                published.AddRange(FallbackDomains);
            published.Add(Today);
            published.Add(One);
            var domains = published.Distinct().ToArray();
            if (force || !discovered) retryAfter = DateTimeOffset.UtcNow.AddSeconds(30);
            cache = (domains, DateTimeOffset.UtcNow.AddMinutes(discovered ? 60 : 2));
            logger.LogInformation("HDFull: {Count} dominios candidatos ({Hosts})",
                domains.Length, string.Join(", ", domains.Select(uri => uri.Host)));
            return domains;
        }
        finally
        {
            refreshLock.Release();
        }
    }

    internal static bool IsHttps(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    internal static bool IsCatalogueOrigin(Uri uri) => IsHttps(uri) && HostPattern.IsMatch(uri.Host);

    internal static Uri Root(Uri uri) => new(uri.GetLeftPart(UriPartial.Authority) + "/");
}
