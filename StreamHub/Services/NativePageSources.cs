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

internal sealed class JkAnimePageSource(HttpClient client) : IMediaSourceProvider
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
        var titles = query.SearchTitles();
        var normalized = titles.Select(CuevanaPageMetadata.Normalize).ToHashSet(StringComparer.Ordinal);
        foreach (var title in titles.Take(3))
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

    internal static Uri[] FindMatches(string html, string kind, HashSet<string> titles)
    {
        var category = kind == "tv" ? "Serie" : "Pelicula";
        return [.. Result.Matches(html).Cast<Match>()
            .Where(item => item.Groups["type"].Value.Contains($">{category}</li>", StringComparison.OrdinalIgnoreCase) &&
                titles.Contains(CuevanaPageMetadata.Normalize(WebUtility.HtmlDecode(item.Groups["title"].Value).Trim())))
            .Select(item => Uri.TryCreate(WebUtility.HtmlDecode(item.Groups["url"].Value), UriKind.Absolute, out var url) ? url : null)
            .OfType<Uri>().Where(url => AnimeCatalog.IsJkAnimePage(url) && url.Segments.Length == 2).Distinct()];
    }

    public async Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        if (!Uri.TryCreate(match.Locator, UriKind.Absolute, out var page) || !AnimeCatalog.IsJkAnimePage(page))
            return new(null, []);
        var number = episode is null ? 1 : episode.Season == 1 ? episode.Number : 0;
        if (number > 0)
        {
            var chapter = new Uri(page, FormattableString.Invariant($"{number}/"));
            if (await ReadPageAsync(chapter, ct) is { } html &&
                html.Contains("id=\"marcar_visto\"", StringComparison.OrdinalIgnoreCase) &&
                html.Contains(FormattableString.Invariant($"data-numero=\"{number}\""), StringComparison.Ordinal))
                return new(chapter, [new(chapter, PlaybackMode.DesktopPage, Name, null, null, null, SourceId: Id)]);
        }
        return new(page, [new(page, PlaybackMode.DesktopPage, "JKAnime (elige el episodio)", null, null, null, SourceId: Id)]);
    }

    private async Task<string?> ReadPageAsync(Uri address, CancellationToken ct)
    {
        using var response = await client.GetAsync(address, ct);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(ct) : null;
    }
}

internal sealed class CuevanaPageSource(HttpClient client, ITmdbClient? tmdb = null) : IMediaSourceProvider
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
        return new(page, [new(page, PlaybackMode.DesktopPage, "Reproductor de la página", null, null, null, SourceId: Id)]);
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
