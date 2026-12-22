using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace StreamHub.Services;

internal sealed class VivariumPageSource : IMediaSourceProvider
{
    public string Id => NativePageAddresses.VivariumId;
    public string Name => "Vivarium";
    public bool SearchesByTitle => true;
    public bool Supports(string mediaType) => mediaType is "movie" or "tv";

    public Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Supports(query.MediaType) || query.TmdbId is not > 0)
            return Task.FromResult<IReadOnlyList<SourceMatch>>([]);
        var title = query.EnglishTitle ?? query.OriginalTitle ?? query.SpanishTitle ?? query.Title;
        return Task.FromResult<IReadOnlyList<SourceMatch>>(
            [new(title, query.Year, FormattableString.Invariant($"{query.MediaType}:{query.TmdbId}"), [])]);
    }

    public Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var type = episode is null ? "movie" : "tv";
        if (match.Locator?.Split(':') is not [var matchedType, var matchedId] || matchedType != type ||
            !int.TryParse(matchedId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            return Task.FromResult(new SourcePlayback(null, []));
        var page = NativePageAddresses.Vivarium(id, match.Title, match.Title, episode?.Season, episode?.Number);
        return Task.FromResult(page is null ? new SourcePlayback(null, []) : new SourcePlayback(page,
            [new(page, PlaybackMode.DesktopPage, "Reproductor de la página", null, null, null, SourceId: Id)]));
    }
}

/// <summary>
/// SoloLatino (sololatino.net): sin API pública y con comprobación anti-bots para las peticiones automáticas, así que, como Vivarium,
/// se abre su ficha en el visor y solo se muestra su reproductor. La dirección se deduce del título; si no existe, el visor lo indica.
/// </summary>
internal sealed class SoloLatinoPageSource : IMediaSourceProvider
{
    public string Id => NativePageAddresses.SoloLatinoId;
    public string Name => "SoloLatino";
    public bool SearchesByTitle => true;
    public bool Supports(string mediaType) => mediaType is "movie" or "tv";

    public Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Supports(query.MediaType) || query.TmdbId is not > 0)
            return Task.FromResult<IReadOnlyList<SourceMatch>>([]);
        var title = query.SpanishTitle ?? query.Title;
        return Task.FromResult<IReadOnlyList<SourceMatch>>(
            [new(title, query.Year, FormattableString.Invariant($"{query.MediaType}:{query.TmdbId}"), [])]);
    }

    public Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var type = episode is null ? "movie" : "tv";
        if (match.Locator?.Split(':') is not [var matchedType, _] || matchedType != type)
            return Task.FromResult(new SourcePlayback(null, []));
        var page = NativePageAddresses.SoloLatino(match.Title, episode?.Season, episode?.Number);
        return Task.FromResult(page is null ? new SourcePlayback(null, []) : new SourcePlayback(page,
            [new(page, PlaybackMode.DesktopPage, "Reproductor de la página", "Latino", null, null,
                LanguageCode: "es-MX", SourceId: Id)]));
    }
}

/// <summary>
/// MiraDeTodo (miradetodo.lol): protegido por Cloudflare, así que se abre en el visor (la verificación la pasa el usuario) y solo se
/// muestra su reproductor, con sus pestañas de idioma y sus opciones.
/// </summary>
internal sealed class MiraDeTodoPageSource : IMediaSourceProvider
{
    public string Id => NativePageAddresses.MiraDeTodoId;
    public string Name => "MiraDeTodo";
    public bool SearchesByTitle => true;
    public bool Supports(string mediaType) => mediaType is "movie" or "tv";

    public Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Supports(query.MediaType) || query.TmdbId is not > 0)
            return Task.FromResult<IReadOnlyList<SourceMatch>>([]);
        var titles = new[] { query.SpanishTitle ?? query.Title, query.OriginalTitle, query.EnglishTitle }
            .Where(title => !string.IsNullOrWhiteSpace(title) && !title.Contains('\n')).Distinct();
        return Task.FromResult<IReadOnlyList<SourceMatch>>(
            [new(query.SpanishTitle ?? query.Title, query.Year, query.MediaType + ":" + string.Join('\n', titles), [])]);
    }

    public Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var type = episode is null ? "movie" : "tv";
        var separator = match.Locator?.IndexOf(':') ?? -1;
        if (separator <= 0 || match.Locator![..separator] != type)
            return Task.FromResult(new SourcePlayback(null, []));
        var page = NativePageAddresses.MiraDeTodo(match.Locator[(separator + 1)..].Split('\n'), episode?.Season, episode?.Number);
        return Task.FromResult(page is null ? new SourcePlayback(null, []) : new SourcePlayback(page,
            [new(page, PlaybackMode.DesktopPage, "Reproductor de la página", null, null, null, SourceId: Id)]));
    }
}

/// <summary>
/// CineHaxPlus (cinehaxplus.com): protegido por Cloudflare, así que se abre su ficha en el visor (la verificación la pasa el usuario)
/// y solo se muestra su reproductor, con su menú de idioma y de servidor.
/// </summary>
internal sealed class CineHaxPageSource : IMediaSourceProvider
{
    public string Id => NativePageAddresses.CineHaxId;
    public string Name => "CineHaxPlus";
    public bool SearchesByTitle => true;
    public bool Supports(string mediaType) => mediaType is "movie" or "tv";

    public Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Supports(query.MediaType) || query.TmdbId is not > 0)
            return Task.FromResult<IReadOnlyList<SourceMatch>>([]);
        return Task.FromResult<IReadOnlyList<SourceMatch>>(
            [new(query.SpanishTitle ?? query.Title, query.Year, FormattableString.Invariant($"{query.MediaType}:{query.TmdbId}"), [])]);
    }

    public Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var type = episode is null ? "movie" : "tv";
        if (match.Locator?.Split(':') is not [var matchedType, _] || matchedType != type)
            return Task.FromResult(new SourcePlayback(null, []));
        var page = NativePageAddresses.CineHax(match.Title, match.Year, episode?.Season, episode?.Number);
        return Task.FromResult(page is null ? new SourcePlayback(null, []) : new SourcePlayback(page,
            [new(page, PlaybackMode.DesktopPage, "Reproductor de la página", null, null, null, SourceId: Id)]));
    }
}

internal sealed class JkAnimePageSource(HttpClient client, ITmdbClient? tmdb = null) : IMediaSourceProvider
{
    private static readonly Regex Result = new(
        """<div\s+class="anime__item__text"[^>]*>\s*<ul>(?<type>.*?)</ul>\s*<h5>\s*<a\s+href="(?<url>[^"]+)"[^>]*>(?<title>[^<]+)</a>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(1));

    public string Id => AnimeCatalog.JkAnimeId;
    public string Name => "JKAnime";
    public bool Supports(string mediaType) => mediaType is "movie" or "tv";
    public bool SearchesByTitle => true;

    public async Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        if (!query.IsAnime || !Supports(query.MediaType)) return [];
        // JKAnime nombra sus fichas en romaji, que no suele coincidir con el título español, inglés ni japonés.
        string[] titles = [.. (await ReadRomajiAsync(query, ct)).Take(2).Concat(query.SearchTitles())
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        var normalized = titles.Select(CuevanaPageMetadata.Normalize).Where(title => title.Length != 0)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var title in titles.Take(5))
        {
            var search = AnimeCatalog.JkAnimeSearch(title, query.OriginalLanguage, query.IsAnime);
            if (search is null) continue;
            var html = await ReadPageAsync(search, ct);
            if (html is null) continue;
            var matches = FindMatches(html, query.MediaType, normalized);
            if (matches.Length == 1) return [new(query.Title, query.Year, matches[0].AbsoluteUri, [])];
        }
        return [];
    }

    private async Task<IReadOnlyList<string>> ReadRomajiAsync(SourceQuery query, CancellationToken ct)
    {
        if (tmdb is null || query.TmdbId is not > 0 || query.OriginalLanguage != "ja") return [];
        try { return await tmdb.GetAlternativeTitlesAsync(query.MediaType, query.TmdbId.Value, ct); }
        catch (TmdbException) when (!ct.IsCancellationRequested) { return []; }
    }

    internal static Uri[] FindMatches(string html, string kind, HashSet<string> titles)
    {
        var category = kind == "tv" ? "Serie" : "Pelicula";
        return [.. Result.Matches(html).Cast<Match>()
            .Where(item => (item.Groups["type"].Value.Contains($">{category}</li>", StringComparison.OrdinalIgnoreCase) || kind == "tv" && item.Groups["type"].Value.Contains(">ONA</li>", StringComparison.OrdinalIgnoreCase)) &&
                titles.Contains(CuevanaPageMetadata.Normalize(WebUtility.HtmlDecode(item.Groups["title"].Value).Trim())))
            .Select(item => Uri.TryCreate(WebUtility.HtmlDecode(item.Groups["url"].Value), UriKind.Absolute, out var url) ? url : null)
            .OfType<Uri>().Where(url => AnimeCatalog.IsJkAnimePage(url) && url.Segments.Length == 2).Distinct()];
    }

    private static readonly Regex Server = new(
        """<a\s[^>]*\bclass="servers\b[^"]*"[^>]*\bhref="#option(?<index>[0-9]{1,2})"\s*>\s*(?<name>[^<]{1,40}?)\s*</a>""",
        RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    internal static IReadOnlyList<(int Index, string Name)> FindServers(string html) =>
        [.. Server.Matches(html).Cast<Match>()
            .Select(item => (int.Parse(item.Groups["index"].Value, CultureInfo.InvariantCulture),
                WebUtility.HtmlDecode(item.Groups["name"].Value).Trim()))
            .Where(item => item.Item2.Length != 0).DistinctBy(item => item.Item1)];

    internal static Uri? FindSeason(string html, string slug, int season)
    {
        var mark = new Regex(FormattableString.Invariant(
            $@"\A{Regex.Escape(slug)}-(?:{season}(?:st|nd|rd|th)-season|season-{season}|{season}(?:st|nd|rd|th)?-temporada|temporada-{season}|s{season}|{season})(?:-|\z)"),
            RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        Uri[] found = [.. Result.Matches(html).Cast<Match>()
            .Where(item => Regex.IsMatch(item.Groups["type"].Value, @">\s*(?:Serie|ONA)\s*</li>", RegexOptions.IgnoreCase))
            .Select(item => Uri.TryCreate(WebUtility.HtmlDecode(item.Groups["url"].Value), UriKind.Absolute, out var url) ? url : null)
            .OfType<Uri>().Where(url => AnimeCatalog.IsJkAnimePage(url) && url.Segments.Length == 2 &&
                mark.IsMatch(url.Segments[1].TrimEnd('/'))).Distinct()];
        return found.Length == 1 ? found[0] : null;
    }

    public async Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        if (!Uri.TryCreate(match.Locator, UriKind.Absolute, out var page) || !AnimeCatalog.IsJkAnimePage(page))
            return new(null, []);
        var number = episode is null ? 1 : episode.Number;
        if (episode is { Season: > 1 })
        {
            // JKAnime publica cada temporada en otra ficha («...-2nd-season», «...-season-2»).
            var slug = page.Segments[1].TrimEnd('/');
            var search = AnimeCatalog.JkAnimeSearch(slug.Replace('-', ' '), "ja", animated: true);
            var html = search is null ? null : await ReadPageAsync(search, ct);
            if (html is not null && FindSeason(html, slug, episode.Season) is { } seasonPage) page = seasonPage;
            else number = 0;
        }
        if (number > 0)
        {
            var chapter = new Uri(page, FormattableString.Invariant($"{number}/"));
            if (await ReadPageAsync(chapter, ct) is { } html &&
                html.Contains("id=\"marcar_visto\"", StringComparison.OrdinalIgnoreCase) &&
                html.Contains(FormattableString.Invariant($"data-numero=\"{number}\""), StringComparison.Ordinal))
            {
                // Cada servidor de JKAnime es una opción del selector, como los de HDFull.
                var servers = FindServers(html);
                return new(chapter, servers.Count == 0
                    ? [new(chapter, PlaybackMode.DesktopPage, Name, null, null, null, SourceId: Id)]
                    : [.. servers.Select(server => new PlaybackSource(AnimeCatalog.JkAnimeServer(chapter, server.Index),
                        PlaybackMode.DesktopPage, $"{Name} · {server.Name}", null, null, null, SourceId: Id))]);
            }
        }
        return new(page, [new(page, PlaybackMode.DesktopPage, "JKAnime (elige el episodio)", null, null, null, SourceId: Id)]);
    }

    private async Task<string?> ReadPageAsync(Uri address, CancellationToken ct)
    {
        using var response = await client.GetAsync(address, ct);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(ct) : null;
    }
}

/// <summary>Solo lo registra el móvil: Cuevana se ofrece servidor a servidor en lugar de abrir su página.</summary>
public sealed class CuevanaServerOptions;

internal sealed class CuevanaPageSource(HttpClient client, ITmdbClient? tmdb = null, CuevanaServerOptions? servers = null) : IMediaSourceProvider
{
    private static Uri Origin => new($"https://{NativePageAddresses.CuevanaDomains.Current}/");
    public string Id => NativePageAddresses.CuevanaId;
    public string Name => "Cuevana (página)";
    public bool SearchesByTitle => true;
    public bool Supports(string mediaType) => mediaType is "movie" or "tv";

    public async Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        if (!Supports(query.MediaType) || string.IsNullOrWhiteSpace(query.Year)) return [];
        var prefix = query.MediaType == "movie" ? "/pelicula/" : "/serie/";
        var titles = await CuevanaPageMetadata.SearchTitlesAsync(query, tmdb, ct);
        var seen = new HashSet<Uri>();
        CuevanaRequestException? failure = null;
        foreach (var title in titles)
        {
            var search = new Uri(QueryHelpers.AddQueryString(new Uri(Origin, "explorar").AbsoluteUri, "s", title));
            var html = await ReadAsync(search, ct);
            foreach (var candidate in Links(html).Where(uri => Regex.IsMatch(uri.AbsolutePath, $"^{prefix}[a-z0-9-]+/?$"))
                         .OrderByDescending(uri => titles.Any(name => Normalize(name) == Normalize(uri.Segments[^1])))
                         .Where(seen.Add).Take(5))
            {
                string document;
                try { document = await ReadAsync(candidate, ct); }
                catch (CuevanaRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.InternalServerError)
                {
                    failure = ex;
                    continue;
                }
                if (query.MediaType == "movie" && CuevanaPageMetadata.MatchesMovie(document, titles, query.Year))
                {
                    var playback = ReadPlayer(candidate, document);
                    return [new(title, query.Year, playback.Page!.AbsoluteUri, playback.Options)];
                }
                if (query.MediaType == "tv")
                {
                    var match = Regex.Match(CuevanaPageMetadata.Title(document), @"^Serie (?<title>.+?) Gratis en HD \((?<year>\d{4})\)$");
                    if (match.Success && match.Groups["year"].Value == query.Year &&
                        titles.Any(value => Normalize(value) == Normalize(match.Groups["title"].Value)))
                        return [new(match.Groups["title"].Value, query.Year, candidate.AbsoluteUri, [])];
                }
            }
        }
        if (failure is not null) throw failure;
        return [];
    }

    public async Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        if (!Uri.TryCreate(match.Locator, UriKind.Absolute, out var page) || !NativePageAddresses.IsCuevana(page) ||
            !page.AbsolutePath.StartsWith(episode is null ? "/pelicula/" : "/serie/", StringComparison.Ordinal))
            return new(null, []);
        if (episode is null) return new(page, match.PreparedOptions,
            match.PreparedOptions.Count == 0 ? "Cuevana no publicó un reproductor en la ficha." : null);
        if (episode.Season < 1 || episode.Number < 1) return new(null, []);
        var prefix = page.AbsolutePath.TrimEnd('/');
        var seasonUrl = new Uri(Origin, FormattableString.Invariant($"{prefix}/temporada-{episode.Season}"));
        var episodePath = FormattableString.Invariant($"{prefix}/episodio-{episode.Season}x{episode.Number}");
        var html = await ReadAsync(seasonUrl, ct);
        var episodeUrl = Links(html).FirstOrDefault(link => link.AbsolutePath.TrimEnd('/') == episodePath);
        if (episodeUrl is null) return new(null, [], "Cuevana no publicó el episodio solicitado en la temporada.");
        html = await ReadAsync(episodeUrl, ct);
        if (!CuevanaPageMetadata.MatchesEpisode(html, match.Title, episode))
            return new(null, [], "La ficha de Cuevana no confirmó el episodio solicitado.");
        return ReadPlayer(episodeUrl, html);
    }

    private SourcePlayback ReadPlayer(Uri page, string html)
    {
        page = new UriBuilder(page) { Host = Origin.IdnHost }.Uri;
        var markup = HDFullHtml.VisibleMarkup(html);
        if (!HDFullHtml.Tags(markup, "div").Any(tag => tag.GetValueOrDefault("id") == "player") ||
            !HDFullHtml.Tags(markup, "li").Any(tag => tag.ContainsKey("data-server")))
            return new(page, [], "Cuevana no publicó servidores en el reproductor de esa ficha.");
        if (servers is not null && Servers(page, html) is { Count: > 0 } options) return new(page, options);
        return new(page, [new(page, PlaybackMode.DesktopPage, "Reproductor de la página", null, null, null, SourceId: Id)]);
    }

    // Cada <li data-server> del reproductor, con el idioma de su pestaña. El enlace de Cuevana envuelve el
    // reproductor real en ?v=<base64>; se abre ese directamente para evitar la capa de anuncios de Cuevana.
    internal static IReadOnlyList<PlaybackSource> Servers(Uri page, string html)
    {
        var result = new List<PlaybackSource>();
        var start = html.IndexOf("id=\"player\"", StringComparison.Ordinal);
        if (start < 0) return result;
        var block = html[start..Math.Min(html.Length, start + 200_000)];
        foreach (Match tab in Regex.Matches(block, @"<li class=""tab-video-item"">(?<body>.*?)</ul>\s*</li>", RegexOptions.Singleline))
        {
            var body = tab.Groups["body"].Value;
            var label = Regex.Match(body, @"class=""tab-item-name"">\s*(?<name>[^<]{1,60})").Groups["name"].Value.Trim();
            var (audio, code) = label.ToLowerInvariant() switch
            {
                var l when l.Contains("latino") => ("Latino", "es-MX"),
                var l when l.Contains("español") || l.Contains("espanol") || l.Contains("castellano") => ("Castellano", "es-ES"),
                var l when l.Contains("subtitulado") || l.Contains("vose") => ("Subtitulado", "en-US"),
                _ => ((string?)null, (string?)null)
            };
            foreach (Match server in Regex.Matches(body,
                         @"<li[^>]*\bdata-server=""(?<url>[^""]{1,2048})""[^>]*>\s*<span>\s*(?<name>[^<]{1,60}?)\s*</span>"))
            {
                if (!Uri.TryCreate(WebUtility.HtmlDecode(server.Groups["url"].Value), UriKind.Absolute, out var wrapper) ||
                    wrapper is not { Scheme: "https", UserInfo.Length: 0, IsDefaultPort: true }) continue;
                var target = Unwrap(wrapper) ?? wrapper;
                var name = Regex.Replace(server.Groups["name"].Value, @"^Servidor\s+", "", RegexOptions.IgnoreCase).Trim();
                result.Add(new(target, PlaybackMode.Embed, $"Cuevana · {name}", audio, audio is null ? label : null, null,
                    LanguageCode: code, SourceId: NativePageAddresses.CuevanaId));
            }
        }
        return result;
    }

    private static Uri? Unwrap(Uri wrapper)
    {
        var value = QueryHelpers.ParseQuery(wrapper.Query).TryGetValue("v", out var encoded) ? encoded.ToString() : null;
        if (string.IsNullOrEmpty(value) || value.Length > 2048) return null;
        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(value.PadRight(value.Length + (4 - value.Length % 4) % 4, '=')));
            return Uri.TryCreate(text, UriKind.Absolute, out var target) &&
                target is { Scheme: "https", UserInfo.Length: 0, IsDefaultPort: true } ? target : null;
        }
        catch (FormatException) { return null; }
    }

    private async Task<string> ReadAsync(Uri url, CancellationToken ct)
    {
        using var response = await RequestAsync(url, ct);
        if (!response.IsSuccessStatusCode)
            throw new CuevanaRequestException($"Cuevana ({url.IdnHost}) devolvió HTTP {(int)response.StatusCode} al leer la ficha.", response.StatusCode);
        await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, ct);
        var html = await response.Content.ReadAsStringAsync(ct);
        if (HDFullChallenge.HasMarkup(html))
            throw new CuevanaRequestException($"Cuevana ({url.IdnHost}) exige verificación del navegador.", response.StatusCode);
        return html;
    }

    private async Task<HttpResponseMessage> RequestAsync(Uri url, CancellationToken ct)
    {
        try { return await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (HttpRequestException ex)
        {
            var reason = ex.InnerException is CuevanaHttpTransport.PublicOriginException dns
                ? dns.Message : ex.HttpRequestError.ToString();
            throw new CuevanaRequestException($"Cuevana · {url.IdnHost} · {reason}");
        }
    }

    private static IEnumerable<Uri> Links(string html) => HDFullHtml.Tags(HDFullHtml.VisibleMarkup(html), "a")
        .Select(tag => Uri.TryCreate(Origin, tag.GetValueOrDefault("href"), out var uri) && NativePageAddresses.IsCuevana(uri)
            ? new Uri(uri.GetLeftPart(UriPartial.Path)) : null).OfType<Uri>().Distinct();

    private static string Normalize(string value) => string.Concat(value.Normalize(NormalizationForm.FormD)
        .Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));
}
