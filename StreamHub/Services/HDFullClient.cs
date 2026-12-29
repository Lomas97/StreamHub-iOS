using System.Text.RegularExpressions;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using StreamHub.Models;

namespace StreamHub.Services;

public sealed class HDFullClient(
    IHDFullDomainProvider domains,
    IOptions<HDFullOptions> options,
    IActiveProfileService profiles,
    HDFullAccountStore accounts,
    ILogger<HDFullClient> logger) : IHDFullClient, IDisposable
{
    private readonly SemaphoreSlim sessionLock = new(1, 1);
    private Session? authenticated;
    private readonly Dictionary<int, (DateTimeOffset RetryAfter, HDFullException Failure)> defaultLoginFailures = [];
    private readonly Func<CookieContainer, HttpMessageHandler>? sessionTransport;

    internal HDFullClient(IHDFullDomainProvider domains, IOptions<HDFullOptions> options,
        IActiveProfileService profiles, HDFullAccountStore accounts, ILogger<HDFullClient> logger,
        Func<CookieContainer, HttpMessageHandler> transport) : this(domains, options, profiles, accounts, logger)
    {
        sessionTransport = transport;
    }

    private Session CreateSession(Uri? origin = null) => new(origin, sessionTransport);
    public Task<HDFullAccountStatus?> GetAccountAsync(CancellationToken ct = default) =>
        WithSessionAsync<HDFullAccountStatus?>(async token =>
        {
            var account = await EnsureDefaultAccountAsync(await ReadActiveAccountAsync(token), token);
            if (account is null)
                return null;
            var origin = new Uri(account.Origin);
            try
            {
                await UseAccountAsync(account, async current =>
                {
                    CheckEnabled();
                    await RunAsync(origin, (session, requestToken) => VerifyAuthenticatedAsync(session, requestToken),
                        current, authenticated);
                    return true;
                }, token);
                return new(account.Username, origin.Host, true);
            }
            catch (HDFullException ex)
            {
                return new(account.Username, origin.Host, false, ex.Message);
            }
        }, ct);

    public Task SignInAsync(string username, string password, CancellationToken ct = default, string? loginHost = null) =>
        WithSessionAsync(token => SignInCoreAsync(username, password, loginHost, token), ct);

    private async Task<bool> SignInCoreAsync(string username, string password, string? loginHost, CancellationToken token, bool useOwnAccount = true)
    {
        CheckEnabled();
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            throw new HDFullException(HDFullFailure.Credentials, "Introduce el usuario y la contraseña de HDFull.");
        if (!Uri.TryCreate(options.Value.BaseUrl, UriKind.Absolute, out var configured) ||
            !HDFullDomainProvider.IsCatalogueOrigin(configured))
            throw new HDFullException(HDFullFailure.InvalidSource, "Configura un dominio HTTPS válido en HDFull:BaseUrl.");

        var profile = await profiles.EnsureLoadedAsync(token) ??
            throw new HDFullException(HDFullFailure.Session, "Selecciona un perfil de StreamHub para vincular HDFull.");
        var origin = HDFullDomainProvider.Root(configured);
        if (!string.IsNullOrEmpty(loginHost) && loginHost != origin.IdnHost)
        {
            var published = await domains.PublishedAsync(token);
            origin = published.FirstOrDefault(d => d.IdnHost == loginHost && HDFullDomainProvider.IsCatalogueOrigin(d))
                ?? throw new HDFullException(HDFullFailure.InvalidSource,
                    "El directorio ya no confirma ese dominio. Actualiza la lista antes de iniciar sesión.");
        }
        using var candidate = CreateSession(origin);
        await RunAsync(origin, async (session, requestToken) =>
        {
            var (loginPage, csrf) = await OpenSessionAsync(session, origin, requestToken);
            if (loginPage.IdnHost != origin.IdnHost || loginPage.AbsolutePath.TrimEnd('/') != "/login")
                throw new HDFullException(HDFullFailure.Parse, "HDFull redirigió el formulario de inicio de sesión.");

            await ReadAsync(session, new Uri(origin, "a/login"), "autenticación", requestToken,
                new() { ["__csrf_magic"] = csrf, ["username"] = username.Trim(),
                    ["password"] = password, ["action"] = "login" }, loginPage);
            await VerifyAuthenticatedAsync(session, requestToken, signingIn: true);
            return true;
        }, token, candidate);
        if (profiles.Current?.Id != profile.Id)
            throw new HDFullException(HDFullFailure.Session, "El perfil de StreamHub cambió durante la vinculación.");
        try
        {
            await accounts.LinkAsync(profile.Id, username.Trim(), origin, candidate.Cookies, token, useOwnAccount);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            throw new HDFullException(HDFullFailure.Verification,
                "No se pudo cifrar la sesión de HDFull. Comprueba el almacén de claves de StreamHub.");
        }
        defaultLoginFailures.Remove(profile.Id);
        return true;
    }

    public Task SignOutAsync(CancellationToken ct = default) =>
        WithSessionAsync(async token =>
        {
            var account = await ReadActiveAccountAsync(token);
            if (account is null || !await accounts.UnlinkAsync(account, token))
                return true;

            var origin = new Uri(account.Origin);
            using var session = CreateSession(origin);
            if (accounts.TryRestore(account, origin, session.Cookies))
                await RunAsync(origin, (current, requestToken) =>
                    ReadAsync(current, new Uri(origin, "logout"), "cierre de sesión", requestToken, referer: origin),
                    token, session);
            return true;
        }, ct);

    public Task<IReadOnlyList<HDFullMatch>> SearchAsync(
        string title, string? year, string mediaType, string? originalTitle = null, CancellationToken ct = default,
        IReadOnlyList<string>? alternateTitles = null, string? imdbId = null) =>
        WithProfileSessionAsync(token => SearchCoreAsync(title, year, mediaType, originalTitle, alternateTitles, imdbId, token), ct);

    private async Task<IReadOnlyList<HDFullMatch>> SearchCoreAsync(
        string title, string? year, string mediaType, string? originalTitle,
        IReadOnlyList<string>? alternateTitles, string? imdbId, CancellationToken ct)
    {
        CheckEnabled();
        var queries = SearchTitles(title, originalTitle, alternateTitles);
        if (queries.Length == 0) return [];
        var normalizedTitles = queries.Select(NormalizeTitle).ToHashSet();
        var failures = new List<HDFullException>();
        var completed = false;

        var active = authenticated;
        var signedOrigin = active?.Origin;
        var available = new Queue<Uri>();
        if (signedOrigin is not null) available.Enqueue(signedOrigin);
        else foreach (var candidate in await domains.GetDomainsAsync(ct)) available.Enqueue(candidate);
        var tried = new HashSet<Uri>();
        var refreshed = false;
        logger.LogInformation("HDFull buscar: sesión autenticada reutilizada={Authenticated}, dominio fijado={Domain}",
            active is not null, active?.Origin?.Host);
        while (available.TryDequeue(out var domain))
        {
            if (!tried.Add(domain)) continue;
            var existing = domain == signedOrigin ? active : null;
            try
            {
                var matches = await RunAsync(domain, async (session, token) =>
                {
                    var (loginPage, csrf) = existing is null
                        ? await OpenSessionAsync(session, domain, token)
                        : await VerifyAuthenticatedAsync(session, token);
                    if (csrf is null)
                        throw new HDFullException(HDFullFailure.Verification,
                            "La sesión está confirmada, pero HDFull no proporcionó el CSRF necesario para buscar.");
                    var root = HDFullDomainProvider.Root(loginPage);
                    var candidates = new List<HDFullMatch>();
                    HDFullException? parseFailure = null;
                    foreach (var query in queries)
                    {
                        var response = await ReadAsync(session, new Uri(root, "buscar"), "búsqueda", token,
                            new() { ["__csrf_magic"] = csrf, ["menu"] = "search", ["query"] = query }, new Uri(root, "episodios"));
                        csrf = HDFullHtml.Csrf(response.Html) ?? csrf;
                        try
                        {
                            var parsed = HDFullSearchResponse.Parse(response.Html, response.Url, response.MediaType, response.Status, logger);
                            candidates.AddRange(parsed);
                            logger.LogInformation("HDFull buscar: consulta={Query}; fichas={Count}", query, parsed.Count);
                        }
                        catch (HDFullException ex) when (ex.Failure == HDFullFailure.Parse)
                        {
                            parseFailure = ex;
                            logger.LogInformation("HDFull buscar: consulta={Query}; respuesta no interpretable", query);
                        }
                    }

                    var selected = SelectSearchMatches(candidates, mediaType, normalizedTitles, year);
                    // Varias fichas con el mismo nombre y sin año en la búsqueda (Dune de 1984 y de 2021): se abre cada
                    // ficha y se queda la que lleva el IMDb o el año pedido.
                    if (selected.Length > 1 && (imdbId is not null || year is not null))
                        selected = await NarrowByPageAsync(session, root, selected, imdbId, year, token);

                    logger.LogInformation(
                        "HDFull {Domain}: búsqueda interpretada en {FinalUrl}, HTTP {HttpStatus}, {Count} fichas, {Selected} seleccionadas, a?o solicitado={Year}, a?os seleccionados={SelectedYears}",
                        domain.Host, session.LastUrl, session.LastStatus, candidates.Count, selected.Length, year,
                        string.Join(",", selected.Select(item => item.Year ?? "-").Distinct()));
                    if (selected.Length == 0)
                    {
                        logger.LogInformation("HDFull buscar: consulta original={Original}; tipo={Type}; año={Year}; candidatos={Candidates}",
                            title, mediaType, year, string.Join(" | ", candidates.DistinctBy(item => item.Url).Take(12)
                                .Select(item => $"{item.Title} ({item.Year ?? "?"}, {item.MediaType})")));
                        if (parseFailure is not null) throw parseFailure;
                    }
                    return selected.Take(12).ToArray();
                }, ct, existing);

                completed = true;
                if (matches.Length > 0 || existing is not null)
                    return matches;
            }
            catch (HDFullException ex)
            {
                if (existing is not null && !AccessFailed(ex)) throw;
                if (!refreshed && AccessFailed(ex))
                {
                    refreshed = true;
                    available.Clear();
                    foreach (var candidate in await domains.RefreshAsync(ct))
                        if (candidate != signedOrigin) available.Enqueue(candidate);
                }
                failures.Add(ex);
                logger.LogInformation("HDFull buscar: dominio={Host}; fallo={Failure}; sesión del perfil={Authenticated}",
                    domain.IdnHost, ex.Failure, existing is not null);
            }
        }

        if (completed)
            return [];

        if (failures.Count > 0 && failures.All(ex => ex.Failure == HDFullFailure.Cloudflare))
            throw new HDFullException(HDFullFailure.Cloudflare,
                $"Cloudflare exige una verificación del navegador en los {failures.Count} dominios de HDFull probados. Abre HDFull en tu navegador para continuar.",
                new AggregateException(failures));

        if (signedOrigin is not null && failures.Any(e => e.Failure == HDFullFailure.Session))
            throw new HDFullException(HDFullFailure.DomainDiscovery,
                $"No se pudo acceder a {signedOrigin.Host}. Los dominios alternativos requieren su propia sesión. Se conserva la cuenta vinculada.",
                new AggregateException(failures));

        var cause = failures.FirstOrDefault(ex => ex.Failure is HDFullFailure.Session or HDFullFailure.Parse)
            ?? failures.FirstOrDefault(ex => ex.Failure == HDFullFailure.Cloudflare)
            ?? failures.FirstOrDefault();
        throw new HDFullException(cause?.Failure ?? HDFullFailure.DomainDiscovery,
            cause?.Message ?? "HDFull no tiene dominios de catálogo disponibles.",
            failures.Count == 0 ? null : new AggregateException(failures));
    }

    private static bool AccessFailed(HDFullException error) => error.Failure is
        HDFullFailure.Connection or HDFullFailure.Timeout or HDFullFailure.Cloudflare or HDFullFailure.Http;

    public Task<HDFullPlayback> ResolvePlaybackAsync(string? url, int? season, int? episode, CancellationToken ct = default) =>
        WithProfileSessionAsync(token => ResolvePlaybackCoreAsync(url, season, episode, token), ct);

    private async Task<HDFullPlayback> ResolvePlaybackCoreAsync(string? url, int? season, int? episode, CancellationToken ct)
    {
        CheckEnabled();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var page) || !HDFullDomainProvider.IsCatalogueOrigin(page) ||
            !IsCataloguePath(page) ||
            authenticated?.Origin?.Host != page.Host && !(await domains.GetDomainsAsync(ct)).Any(domain => domain.Host == page.Host))
            throw new HDFullException(HDFullFailure.InvalidSource, "El enlace no corresponde a una ficha de HDFull.");

        Uri? alternate = null;
        if (season is not null || episode is not null)
        {
            if (season is null or < 0 || episode is null or < 1 ||
                !page.AbsolutePath.StartsWith("/serie/", StringComparison.Ordinal))
                throw new HDFullException(HDFullFailure.InvalidSource, "La temporada o el episodio no es válido.");

            if (page.AbsolutePath.Trim('/').Split('/').Length == 2)
            {
                var series = page.GetLeftPart(UriPartial.Path).TrimEnd('/');
                page = new Uri(series + FormattableString.Invariant($"/temporada-{season}/episodio-{episode}"));
                if (episode is < 10)
                    alternate = new Uri(series + FormattableString.Invariant($"/temporada-{season}/episodio-{episode:00}"));
            }
            else if (!TryEpisodePath(page, out _, out var linkSeason, out var linkEpisode) ||
                linkSeason != season || linkEpisode != episode)
                throw new HDFullException(HDFullFailure.InvalidSource, "El enlace de HDFull apunta a otro episodio.");

            logger.LogInformation("HDFull episodio: {Host}{Path}; temporada={Season}; episodio={Episode}",
                page.IdnHost, page.AbsolutePath, season, episode);
        }

        try { return await ReadPlaybackAsync(page, alternate, ct); }
        catch (HDFullException error) when (AccessFailed(error))
        {
            foreach (var candidate in (await domains.RefreshAsync(ct)).Distinct())
            {
                if (candidate.IdnHost == page.IdnHost) continue;
                try
                {
                    // Only the validated catalogue path is portable, never cookies or query parameters.
                    var result = await ReadPlaybackAsync(new UriBuilder(page) { Host = candidate.IdnHost, Query = "", Fragment = "" }.Uri,
                        alternate is null ? null : new UriBuilder(alternate) { Host = candidate.IdnHost }.Uri, ct);
                    if (result.Versions.Any(v => v.Url is not null)) return result;
                }
                catch (HDFullException other) when (other.Failure != HDFullFailure.SessionExpired)
                {
                    logger.LogInformation("HDFull ficha alternativa {Host}: {Failure}", candidate.IdnHost, other.Failure);
                }
            }
            throw;
        }
    }

    private async Task<HDFullPlayback> ReadPlaybackAsync(Uri page, Uri? alternate, CancellationToken ct)
    {
        var active = authenticated?.Origin?.Host == page.Host ? authenticated : null;
        return await RunAsync(HDFullDomainProvider.Root(page), async (session, token) =>
        {
            if (active is not null)
                await VerifyAuthenticatedAsync(session, token);

            (Uri Url, string Html, string? MediaType, int Status) response;
            try { response = await ReadAsync(session, page, "ficha de reproducción", token); }
            catch (HDFullException ex) when (ex.Failure == HDFullFailure.NotFound && alternate is not null)
            {
                logger.LogInformation("HDFull episodio: la ruta publicada devolvió 404. Probando {Host}{Path}.",
                    alternate.IdnHost, alternate.AbsolutePath);
                response = await ReadAsync(session, alternate, "ficha de reproducción", token);
            }
            if (!SameCatalogueItem(page, response.Url))
                throw new HDFullException(HDFullFailure.Parse, "HDFull redirigió la ficha a otro contenido.");
            var allowed = options.Value.EmbedProviders;
            var data = HDFullVersionData.Read(response.Html, response.MediaType);
            var registry = data.NeedsTemplates ? "sin referencia reconocida" : "no necesaria";
            if (data.NeedsTemplates && data.ProviderScript)
            {
                var providerPage = new Uri(HDFullDomainProvider.Root(response.Url), "js/providers.js");
                try
                {
                    var providerData = await ReadAsync(session, providerPage, "catálogo de inserción", token);
                    data.ReadJson(providerData.Html);
                    registry = FormattableString.Invariant($"HTTP {providerData.Status}, caracteres {providerData.Html.Length}");
                }
                catch (HDFullException ex)
                {
                    registry = ex.Failure.ToString();
                }
            }

            var versions = HDFullPlaybackParser.Parse(response.Html, response.Url, allowed)
                .Concat(data.Resolve(response.Url, allowed)).Distinct().ToArray();
            var diagnostic = HDFullPlaybackDiagnostic.Create(response.Html, response.Status, response.MediaType,
                response.Url.Host, active is not null, data, registry, versions);
            logger.LogInformation("HDFull reproducción:{NewLine}{Diagnostic}", Environment.NewLine, diagnostic.Report);
            var hasPlayableVersion = versions.Any(version => version.Url is not null);
            return new HDFullPlayback(response.Url, versions,
                hasPlayableVersion ? null : diagnostic.Message, hasPlayableVersion ? null : diagnostic.Report);
        }, ct, active);
    }

    private void CheckEnabled()
    {
        if (!options.Value.Enabled)
            throw new HDFullException(HDFullFailure.Disabled, "La integración con HDFull está desactivada.");
    }

    private static bool IsCataloguePath(Uri page)
    {
        var path = page.AbsolutePath.Trim('/').Split('/');
        return path.Length == 2 && path[0] is "pelicula" or "serie" ||
            TryEpisodePath(page, out _, out _, out _);
    }

    private static bool SameCatalogueItem(Uri requested, Uri result)
    {
        if (!IsCataloguePath(result)) return false;
        if (requested.AbsolutePath.TrimEnd('/') == result.AbsolutePath.TrimEnd('/')) return true;
        return TryEpisodePath(requested, out var series, out var season, out var episode) &&
            TryEpisodePath(result, out var otherSeries, out var otherSeason, out var otherEpisode) &&
            series == otherSeries && season == otherSeason && episode == otherEpisode;
    }

    private static bool TryEpisodePath(Uri page, out string series, out int season, out int episode)
    {
        series = "";
        season = episode = 0;
        var path = page.AbsolutePath.Trim('/').Split('/');
        if (path is not ["serie", var slug, var seasonPart, var episodePart] || slug.Length == 0 ||
            !seasonPart.StartsWith("temporada-", StringComparison.Ordinal) ||
            !episodePart.StartsWith("episodio-", StringComparison.Ordinal) ||
            !int.TryParse(seasonPart.AsSpan("temporada-".Length), NumberStyles.None, CultureInfo.InvariantCulture, out season) ||
            !int.TryParse(episodePart.AsSpan("episodio-".Length), NumberStyles.None, CultureInfo.InvariantCulture, out episode) ||
            episode < 1)
            return false;
        series = slug;
        return true;
    }

    private async Task<(Uri Page, string Csrf)> OpenSessionAsync(Session session, Uri domain, CancellationToken ct)
    {
        var login = await ReadAsync(session, new Uri(domain, "login"), "inicio de sesión", ct);
        var csrf = HDFullHtml.Csrf(login.Html);
        if (string.IsNullOrWhiteSpace(csrf))
            throw new HDFullException(HDFullFailure.Parse, "HDFull no proporcionó el token CSRF en la página de sesión.");

        logger.LogInformation("HDFull {Domain}: página de sesión con CSRF en {FinalUrl}, HTTP {HttpStatus}",
            domain.Host, session.LastUrl, session.LastStatus);
        return (login.Url, csrf);
    }

    private void VerifyLoginResponse(string body, int httpStatus)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            var status = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("status", out var property)
                ? property : default;
            var accepted = status.ValueKind == JsonValueKind.String && status.ValueEquals("OK");
            var fields = root.ValueKind == JsonValueKind.Object ? root.EnumerateObject().Count() : 0;
            logger.LogInformation(
                "HDFull POST /a/login: JSON {RootKind}, {FieldCount} campos de primer nivel, status {StatusKind}, status OK={StatusOk}",
                root.ValueKind, fields, status.ValueKind, accepted);
            if (httpStatus is < 200 or >= 300)
                return;
            if (status.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(status.GetString()))
                throw new HDFullException(HDFullFailure.Parse, "La respuesta de autenticación de HDFull carece de un status reconocible.");
            if (!accepted)
                throw new HDFullException(HDFullFailure.Credentials, "HDFull rechazó las credenciales o la cuenta.");
        }
        catch (JsonException)
        {
            logger.LogInformation("HDFull POST /a/login: el cuerpo no es JSON válido");
            if (httpStatus is >= 200 and < 300)
                throw new HDFullException(HDFullFailure.Parse, "La respuesta de autenticación de HDFull no era JSON válido.");
        }
    }

    private async Task<(Uri Page, string? Csrf)> VerifyAuthenticatedAsync(
        Session session, CancellationToken ct, bool signingIn = false)
    {
        var origin = session.Origin!;
        var loginUrl = new Uri(origin, "login");
        var page = await ReadAsync(session, loginUrl, "verificación de sesión", ct);
        var login = InspectSessionPage((page.Url, page.Html), origin);
        if (login.SignedIn)
            return (page.Url, login.Csrf);

        // El formulario de entrada y la portada pueden usar plantillas distintas.
        var home = await ReadAsync(session, origin, "verificación de sesión", ct);
        var catalogue = InspectSessionPage((home.Url, home.Html), origin);
        if (catalogue.SignedIn)
            return (home.Url, catalogue.Csrf ?? login.Csrf);

        if (login.HasLoginFields || catalogue.HasLoginFields)
            throw new HDFullException(signingIn ? HDFullFailure.SessionUnconfirmed : HDFullFailure.SessionExpired,
                signingIn
                    ? "HDFull aceptó el inicio de sesión, pero las páginas de verificación siguen mostrando el formulario de acceso."
                    : "La sesión de HDFull ha caducado. Vuelve a iniciar sesión.");

        throw new HDFullException(HDFullFailure.Verification,
            "El verificador de HDFull no reconoció el HTML de la página de sesión ni de la portada.");
    }

    private (bool SignedIn, bool HasLoginFields, string? Csrf) InspectSessionPage((Uri Url, string Html) page, Uri origin)
    {
        var markup = HDFullHtml.VisibleMarkup(page.Html);
        var fields = HDFullHtml.Tags(markup, "input").Select(tag => tag.GetValueOrDefault("name")).ToHashSet();
        var loginFields = fields.Contains("username") && fields.Contains("password");
        var logoutLinks = HDFullHtml.Tags(markup, "a")
            .Where(tag => Uri.TryCreate(page.Url, tag.GetValueOrDefault("href")?.Trim(), out var url) &&
                HDFullDomainProvider.IsCatalogueOrigin(url) && url.Host == origin.Host &&
                url.AbsolutePath.TrimEnd('/') == "/logout").ToArray();
        var headerSignout = logoutLinks.Any(tag =>
            string.Equals(tag.GetValueOrDefault("id")?.Trim(), "header-signout", StringComparison.OrdinalIgnoreCase));
        var csrf = HDFullHtml.Csrf(markup);
        logger.LogInformation(
            "HDFull verificación {Url}: formulario de acceso={LoginForm}, enlaces de salida del mismo origen={LogoutLinks}, header-signout={HeaderSignout}, CSRF presente={CsrfPresent}",
            page.Url.GetLeftPart(UriPartial.Path), loginFields, logoutLinks.Length, headerSignout, !string.IsNullOrWhiteSpace(csrf));
        return (headerSignout || logoutLinks.Length > 0 && !loginFields, loginFields,
            string.IsNullOrWhiteSpace(csrf) ? null : csrf);
    }

    private async Task<StreamHub.Data.HDFullAccount?> ReadActiveAccountAsync(CancellationToken ct)
    {
        var profile = await profiles.EnsureLoadedAsync(ct);
        return profile is null ? null : await accounts.ReadAsync(profile.Id, ct);
    }

    private Task<T> WithProfileSessionAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct) =>
        WithSessionAsync(async token =>
        {
            var account = await EnsureDefaultAccountAsync(await ReadActiveAccountAsync(token), token);
            if (account is null) return await operation(token);
            try { return await UseAccountAsync(account, operation, token); }
            catch (HDFullException ex) when (IsDefaultAccount(account) &&
                ex.Failure is HDFullFailure.SessionExpired or HDFullFailure.Session)
            {
                var current = await ReadActiveAccountAsync(token);
                if (current?.LinkId != account.LinkId) throw;
                var renewed = await EnsureDefaultAccountAsync(current, token, renew: true);
                if (renewed is null) throw;
                return await UseAccountAsync(renewed, operation, token);
            }
        }, ct);

    private bool IsDefaultAccount(StreamHub.Data.HDFullAccount account) =>
        !account.UseOwnAccount && options.Value.HasDefaultAccount && string.Equals(account.Username, options.Value.DefaultUsername, StringComparison.Ordinal);

    private async Task<StreamHub.Data.HDFullAccount?> EnsureDefaultAccountAsync(
        StreamHub.Data.HDFullAccount? account, CancellationToken ct, bool renew = false)
    {
        var config = options.Value;
        if (!config.Enabled || !config.HasDefaultAccount || (account is not null &&
            (account.UseOwnAccount || (IsDefaultAccount(account) && !renew && account.ProtectedCookies is not null)))) return account;

        var profile = await profiles.EnsureLoadedAsync(ct);
        if (profile is null) return account;
        if (defaultLoginFailures.TryGetValue(profile.Id, out var failure) && failure.RetryAfter > DateTimeOffset.UtcNow)
            throw new HDFullException(failure.Failure.Failure, failure.Failure.Message);
        try
        {
            await SignInCoreAsync(config.DefaultUsername!, config.DefaultPassword!, loginHost: null, ct, useOwnAccount: false);
            return await accounts.ReadAsync(profile.Id, ct);
        }
        catch (HDFullException ex)
        {
            var problem = new HDFullException(ex.Failure,
                $"La cuenta predeterminada de HDFull TV no pudo iniciar sesión. {ex.Message} Puedes vincular otra en Ajustes.");
            defaultLoginFailures[profile.Id] = (DateTimeOffset.UtcNow.AddMinutes(2), problem);
            throw problem;
        }
    }

    private async Task<T> UseAccountAsync<T>(StreamHub.Data.HDFullAccount account,
        Func<CancellationToken, Task<T>> operation, CancellationToken ct)
    {
        if (!Uri.TryCreate(account.Origin, UriKind.Absolute, out var origin) ||
            !HDFullDomainProvider.IsCatalogueOrigin(origin) || origin != HDFullDomainProvider.Root(origin))
            throw new HDFullException(HDFullFailure.InvalidSource, "El dominio de la cuenta vinculada no es válido.");

        using var session = CreateSession(origin);
        if (!accounts.TryRestore(account, origin, session.Cookies))
            throw new HDFullException(HDFullFailure.SessionExpired, "La sesión guardada de HDFull no está disponible. Vuelve a iniciar sesión.");

        authenticated = session;
        try
        {
            var result = await operation(ct);
            await accounts.UpdateCookiesAsync(account, origin, session.Cookies, ct);
            return result;
        }
        catch (HDFullException ex) when (ex.Failure is HDFullFailure.SessionExpired or HDFullFailure.Session)
        {
            await accounts.UpdateCookiesAsync(account, origin, null, ct);
            throw;
        }
        finally
        {
            authenticated = null;
        }
    }

    private async Task<T> WithSessionAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct)
    {
        await sessionLock.WaitAsync(ct);
        try
        {
            return await operation(ct);
        }
        finally
        {
            sessionLock.Release();
        }
    }

    private void ClearSession()
    {
        authenticated?.Dispose();
        authenticated = null;
    }

    public void Dispose() => ClearSession();

    private async Task<T> RunAsync<T>(Uri domain, Func<Session, CancellationToken, Task<T>> operation, CancellationToken ct, Session? existing = null)
    {
        using var temporary = existing is null ? CreateSession() : null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var session = existing ?? temporary!;
        try
        {
            return await operation(session, timeout.Token);
        }
        catch (HttpRequestException ex)
        {
            LogFailure(ex, domain, session, ex.HttpRequestError.ToString());
            var detail = ex.InnerException switch
            {
                CuevanaHttpTransport.PublicOriginException dns => dns.Message,
                System.Net.Sockets.SocketException socket => $"Red de Windows ({socket.SocketErrorCode}).",
                _ when ex.HttpRequestError == HttpRequestError.SecureConnectionError => "Falló la conexión segura TLS.",
                _ => ex.HttpRequestError.ToString()
            };
            throw new HDFullException(HDFullFailure.Connection, $"HDFull · {domain.Host} · {session.Stage}. {detail}", ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            LogFailure(ex, domain, session, HDFullFailure.Timeout.ToString());
            throw new HDFullException(HDFullFailure.Timeout, $"Se agotó el tiempo de espera de {domain.Host}.", ex);
        }
        catch (HDFullException ex)
        {
            LogFailure(ex, domain, session, ex.Failure.ToString());
            throw;
        }
    }

    private void LogFailure(Exception ex, Uri domain, Session session, string reason) =>
        logger.LogWarning(ex,
            "HDFull {Domain}: {Stage}, URL final {FinalUrl}, HTTP {HttpStatus}, fallo {Reason}: {Detail}",
            domain.Host, session.Stage, session.LastUrl, session.LastStatus?.ToString(CultureInfo.InvariantCulture) ?? "sin respuesta",
            reason, ex.Message);

    private async Task<(Uri Url, string Html, string? MediaType, int Status)> ReadAsync(Session session, Uri uri, string stage, CancellationToken ct,
        Dictionary<string, string>? form = null, Uri? referer = null)
    {
        for (var redirects = 0; redirects <= 5; redirects++)
        {
            session.Stage = stage;
            session.LastUrl = uri.GetLeftPart(UriPartial.Path);
            session.LastStatus = null;
            using var request = new HttpRequestMessage(form is null ? HttpMethod.Get : HttpMethod.Post, uri);
            if (form is not null)
            {
                request.Content = new FormUrlEncodedContent(form);
                request.Headers.Add("Origin", uri.GetLeftPart(UriPartial.Authority));
            }
            request.Headers.Referrer = referer?.Host == uri.Host ? referer : null;
            logger.LogDebug("HDFull {Stage}: {Method} {Host}{Path}", stage, request.Method, uri.Host, uri.AbsolutePath);
            var requestCookies = session.Cookies.GetCookies(uri).Count;
            using var response = await session.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var status = (int)response.StatusCode;
            var setCookies = response.Headers.TryGetValues("Set-Cookie", out var cookieHeaders) ? cookieHeaders.Count() : 0;
            if (session.Origin is { } sessionOrigin)
                logger.LogInformation(
                    "HDFull {Stage}: {Method} {Url}, HTTP {Status}, Content-Type {MediaType}, Set-Cookie {SetCookies}, cookies aptas antes de enviar {Before}, tras recibir {After}, aptas para /login {LoginCookies}, aptas para portada {HomeCookies}",
                    stage, request.Method, session.LastUrl, status, response.Content.Headers.ContentType?.MediaType,
                    setCookies, requestCookies, session.Cookies.GetCookies(uri).Count,
                    session.Cookies.GetCookies(new Uri(sessionOrigin, "login")).Count,
                    session.Cookies.GetCookies(sessionOrigin).Count);
            session.LastStatus = status;
            var ray = response.Headers.TryGetValues("CF-Ray", out var rays) ? rays.FirstOrDefault() : null;
            logger.LogInformation("HDFull {Stage}: HTTP {Status} de {Host}{Path} (CF-Ray: {Ray})",
                stage, status, uri.Host, uri.AbsolutePath, ray);
            if (HDFullChallenge.HasHeader(response))
                throw Challenge(uri, stage, status, "cabecera cf-mitigated");

            if (status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
            {
                var next = new Uri(uri, location);
                logger.LogInformation("HDFull {Stage}: redirección HTTP {Status} de {Origin} a {Destination}, cambia dominio={HostChanged}",
                    stage, status, uri.GetLeftPart(UriPartial.Authority), next.GetLeftPart(UriPartial.Authority), next.Host != uri.Host);
                if (stage == "autenticación")
                    throw new HDFullException(HDFullFailure.Http, "HDFull redirigió el envío de credenciales.");
                if (session.Origin is { } origin && next.Host != origin.Host)
                    throw new HDFullException(HDFullFailure.Http, "HDFull redirigió la sesión a otro dominio.");
                var allowed = next.Host == uri.Host ||
                    (await domains.GetDomainsAsync(ct)).Any(domain => domain.Host == next.Host);
                if (!allowed || !HDFullDomainProvider.IsCatalogueOrigin(next) || form is not null && next.Host != uri.Host)
                    throw new HDFullException(HDFullFailure.Http, $"HDFull devolvió una redirección no permitida durante {stage}.");
                if (status is 301 or 302 or 303)
                    form = null;
                referer = uri;
                uri = next;
                continue;
            }

            await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, ct);
            var html = await response.Content.ReadAsStringAsync(ct);
            if (HDFullChallenge.HasMarkup(html))
                throw Challenge(uri, stage, status, "HTML de verificación");

            if (stage == "autenticación")
                VerifyLoginResponse(html, status);

            if (status == 401 && stage == "autenticación")
                throw new HDFullException(HDFullFailure.Credentials, "HDFull rechazó las credenciales o la cuenta.");
            if (status is 401 or 419 || status == 403 && html.Contains("csrf", StringComparison.OrdinalIgnoreCase) ||
                response.IsSuccessStatusCode && uri.AbsolutePath.TrimEnd('/') == "/login" &&
                stage is "búsqueda" or "ficha de reproducción")
                throw new HDFullException(session.Origin is null ? HDFullFailure.Session : HDFullFailure.SessionExpired,
                    $"HDFull requiere una sesión válida en {uri.Host} durante {stage} (HTTP {status}).");

            if (status == 404 && stage == "ficha de reproducción")
                throw new HDFullException(HDFullFailure.NotFound, "HDFull no encontró la ficha solicitada (HTTP 404).");
            if (!response.IsSuccessStatusCode)
                throw new HDFullException(HDFullFailure.Http, $"HDFull devolvió HTTP {status} en {uri.Host} durante {stage}.");

            return (uri, html, response.Content.Headers.ContentType?.MediaType, status);
        }

        throw new HDFullException(HDFullFailure.Http, $"HDFull devolvió demasiadas redirecciones durante {stage}.");
    }

    private static HDFullException Challenge(Uri url, string stage, int status, string signal) =>
        new(HDFullFailure.Cloudflare,
            $"Cloudflare exige una verificación del navegador en {url.Host} durante {stage} (HTTP {status}, {signal}).");

    internal static string[] SearchTitles(string title, string? originalTitle, IReadOnlyList<string>? alternateTitles) =>
        new[] { originalTitle, title }.Concat(alternateTitles ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static readonly Regex PageImdb = new(@"\btt\d{7,9}\b", RegexOptions.CultureInvariant);
    private static readonly Regex PageYear = new(
        @"(?:datePublished|dateCreated|releaseDate|data-year|itemprop=""?(?:dateCreated|datePublished)|A(?:ñ|&ntilde;|n)o|Fecha de estreno|Estreno)[^0-9<]{0,60}(?:<[^>]{0,120}>\s*){0,3}(?<year>(?:19|20)\d{2})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private async Task<HDFullMatch[]> NarrowByPageAsync(Session session, Uri root, HDFullMatch[] selected, string? imdbId, string? year,
        CancellationToken ct)
    {
        var byYear = new List<HDFullMatch>();
        foreach (var match in selected.Take(6))
        {
            if (!Uri.TryCreate(match.Url, UriKind.Absolute, out var page)) continue;
            string html;
            try { html = (await ReadAsync(session, page, "ficha", ct, referer: root)).Html; }
            catch (HDFullException) { continue; }
            var ids = PageImdb.Matches(html).Select(item => item.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var pageYear = PageYear.Match(html) is { Success: true } found ? found.Groups["year"].Value : null;
            logger.LogInformation("HDFull ficha {Url}: IMDb={Ids}; año={Year}", page.AbsolutePath, string.Join(",", ids.Take(3)), pageYear ?? "-");
            if (imdbId is not null && ids.Length > 0 && ids.Length <= 3)
            {
                if (ids.Contains(imdbId, StringComparer.OrdinalIgnoreCase)) return [match with { Year = pageYear ?? match.Year }];
                continue;
            }
            if (year is not null && pageYear == year) byYear.Add(match with { Year = pageYear });
        }
        return byYear.Count > 0 ? [.. byYear] : selected;
    }

    internal static HDFullMatch[] SelectSearchMatches(IEnumerable<HDFullMatch> candidates, string mediaType,
        IReadOnlySet<string> normalizedTitles, string? year)
    {
        var matching = candidates.Where(item => item.MediaType == mediaType &&
                normalizedTitles.Contains(NormalizeTitle(item.Title)))
            .DistinctBy(item => item.Url).ToArray();
        if (string.IsNullOrEmpty(year))
            return matching;

        var exact = matching.Where(item => item.Year == year).ToArray();
        if (exact.Length > 0) return exact;

        // A film may be indexed by its festival premiere or its theatrical release.
        // Accept an adjacent year only when the catalogue identifies a single candidate.
        if (mediaType == "movie" && matching.Length == 1 &&
            int.TryParse(year, out var requested) && int.TryParse(matching[0].Year, out var actual) &&
            Math.Abs((long)actual - requested) == 1)
            return matching;

        return matching.Where(item => item.Year is null).ToArray();
    }

    private static string NormalizeTitle(string title)
    {
        var result = new StringBuilder();
        foreach (var character in title.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                continue;
            result.Append(char.IsLetterOrDigit(character) ? char.ToLowerInvariant(character) : ' ');
        }
        return string.Join(' ', result.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private sealed class Session : IDisposable
    {
        public Session(Uri? origin, Func<CookieContainer, HttpMessageHandler>? transport)
        {
            Origin = origin;
            Client = new HttpClient(transport?.Invoke(Cookies) ?? new SocketsHttpHandler
            {
                ConnectCallback = (context, token) => CuevanaHttpTransport.ConnectAsync(
                    context.DnsEndPoint.Host, context, true, token),
                UseProxy = false,
                CookieContainer = Cookies,
                UseCookies = true,
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.All
            }) { Timeout = Timeout.InfiniteTimeSpan };
            Client.DefaultRequestHeaders.UserAgent.ParseAdd("StreamHub/1.0");
        }

        public Uri? Origin { get; }
        public HttpClient Client { get; }
        public CookieContainer Cookies { get; } = new();
        public void Dispose() => Client.Dispose();
        public string? Stage { get; set; }
        public string? LastUrl { get; set; }
        public int? LastStatus { get; set; }
    }
}
