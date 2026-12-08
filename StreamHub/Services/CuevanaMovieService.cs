using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace StreamHub.Services;

public sealed class CuevanaMovieService(HttpClient client, CuevanaLinkResolver resolver)
{
    private static readonly Uri Origin = new("https://cuevana3t.pro/");
    private static readonly Regex LanguageGroup = new(
        """<li\b[^>]*\bclass\s*=\s*["'][^"']*\btab-video-item\b[^"']*["'][^>]*>""",
        RegexOptions.IgnoreCase);
    private static readonly Regex LanguageTitle = new(
        """<div\b[^>]*\bclass\s*=\s*["'][^"']*\btab-item-name\b[^"']*["'][^>]*>(?<label>[^<]+)""",
        RegexOptions.IgnoreCase);
    private static readonly Regex MovieTitle = new(
        @"^Película\s+(?<title>.+?)\s+Gratis Online\s+\((?<year>\d{4})\)$",
        RegexOptions.IgnoreCase);

    internal async Task<IReadOnlyList<Uri>> FindPlayersAsync(string title, string? originalTitle, string year,
        string language, CancellationToken cancellationToken)
    {
        var result = await FindLanguagesAsync(title, originalTitle, year, [language], cancellationToken);
        return result.GetValueOrDefault(language) ?? [];
    }

    internal async Task<IReadOnlyDictionary<string, IReadOnlyList<Uri>>> FindLanguagesAsync(
        string title, string? originalTitle, string year, IReadOnlyList<string> languages, CancellationToken cancellationToken)
    {
        var titles = new[] { title, originalTitle }.Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var seen = new HashSet<Uri>();
        foreach (var query in titles)
        {
            var search = new Uri(QueryHelpers.AddQueryString(new Uri(Origin, "explorar").AbsoluteUri, "s", query));
            var results = await ReadAsync(search, "buscar películas", cancellationToken);
            foreach (var movie in FindMovieLinks(results).Where(seen.Add).Take(8))
            {
                string html;
                try
                {
                    html = await ReadAsync(movie, "abrir una ficha", cancellationToken);
                }
                catch (CuevanaRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    continue;
                }
                if (!MatchesMovie(html, titles, year))
                    continue;

                var players = languages.ToDictionary(language => language, language => SelectPlayers(html, language, resolver));
                if (players.Values.Any(options => options.Count > 0))
                    return players;
            }
        }

        return new Dictionary<string, IReadOnlyList<Uri>>();
    }

    private async Task<string> ReadAsync(Uri uri, string stage, CancellationToken ct)
    {
        for (var redirects = 0; redirects <= 4; redirects++)
        {
            try
            {
                using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
                var status = response.StatusCode;
                if (response.Headers.TryGetValues("cf-mitigated", out var mitigation) &&
                    mitigation.Contains("challenge", StringComparer.OrdinalIgnoreCase))
                    throw new CuevanaRequestException($"Cloudflare exige verificación al {stage} (HTTP {(int)status}).", status);

                if ((int)status is 301 or 302 or 303 or 307 or 308)
                {
                    if (response.Headers.Location is { } location &&
                        Uri.TryCreate(uri, location.OriginalString, out var target) && IsCuevanaOrigin(target))
                    {
                        uri = target;
                        continue;
                    }
                    throw new CuevanaRequestException($"Cuevana devolvió una redirección fuera del sitio autorizado al {stage} (HTTP {(int)status}).", status);
                }

                if (!response.IsSuccessStatusCode)
                    throw new CuevanaRequestException($"Cuevana devolvió HTTP {(int)status} al {stage}.", status);

                await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, ct);
                var html = await response.Content.ReadAsStringAsync(ct);
                if (HDFullChallenge.HasMarkup(html))
                    throw new CuevanaRequestException($"Cloudflare exige verificación al {stage} (HTTP {(int)status}).", status);
                return html;
            }
            catch (HttpRequestException ex) when (ex.InnerException is CuevanaHttpTransport.PublicOriginException originError)
            {
                throw new CuevanaRequestException(originError.Message);
            }
            catch (HttpRequestException ex)
            {
                throw new CuevanaRequestException($"No se pudo conectar con cuevana3t.pro al {stage} ({ex.HttpRequestError}).");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new CuevanaRequestException($"Cuevana tardó demasiado en responder al {stage}.");
            }
        }

        throw new CuevanaRequestException($"Cuevana devolvió demasiadas redirecciones al {stage}.");
    }

    private static bool IsCuevanaOrigin(Uri uri) => uri.Scheme == "https" &&
        uri.IdnHost == Origin.IdnHost && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    internal async Task<IReadOnlyList<SourceMatch>> FindSeriesAsync(SourceQuery query, CancellationToken ct)
    {
        var titles = new[] { query.Title, query.OriginalTitle }.OfType<string>()
            .Where(title => !string.IsNullOrWhiteSpace(title)).Distinct(StringComparer.OrdinalIgnoreCase);
        var matches = new List<SourceMatch>();
        foreach (var title in titles)
        {
            var search = new Uri(QueryHelpers.AddQueryString(new Uri(Origin, "explorar").AbsoluteUri, "s", title));
            var html = await ReadAsync(search, "buscar series", ct);
            matches.AddRange(FindSeriesLinks(html).Where(url =>
                Normalize(url.AbsolutePath.TrimEnd('/').Split('/')[^1]) == Normalize(title))
                .Select(url => new SourceMatch(title, query.Year, url.AbsoluteUri, [])));
        }
        return matches.DistinctBy(match => match.Locator).ToArray();
    }

    internal async Task<SourcePlayback> FindEpisodeAsync(SourceMatch match, SourceEpisode episode, CancellationToken ct)
    {
        if (!Uri.TryCreate(match.Locator, UriKind.Absolute, out var series) || !IsCuevanaOrigin(series) ||
            !Regex.IsMatch(series.AbsolutePath, @"^/serie/[a-z0-9-]+/?$") || episode.Season < 1 || episode.Number < 1)
            return new(null, []);

        var prefix = series.AbsolutePath.TrimEnd('/');
        var episodePath = $"{prefix}/episodio-{episode.Season}x{episode.Number}";
        var html = await ReadAsync(series, "abrir la ficha de la serie", ct);
        var episodeUrl = FindLinks(html).FirstOrDefault(url => url.AbsolutePath.TrimEnd('/') == episodePath);
        if (episodeUrl is null)
        {
            var seasonPath = $"{prefix}/temporada-{episode.Season}";
            var season = FindLinks(html).FirstOrDefault(url => url.AbsolutePath.TrimEnd('/') == seasonPath);
            if (season is not null)
            {
                html = await ReadAsync(season, "abrir la temporada", ct);
                episodeUrl = FindLinks(html).FirstOrDefault(url => url.AbsolutePath.TrimEnd('/') == episodePath);
            }
        }
        if (episodeUrl is null)
            return new(null, [], "Cuevana no publicó un enlace al episodio solicitado.");

        html = await ReadAsync(episodeUrl, "abrir el episodio", ct);
        if (!MatchesEpisode(html, match.Title, episode))
            throw new CuevanaRequestException("Cuevana devolvió una página que no identifica el episodio solicitado.");
        var counts = new List<string>();
        var options = new List<PlaybackSource>();
        foreach (var language in new[] { "es-ES", "es-MX", "en-US" })
        {
            var players = SelectPlayers(html, language, resolver, out var detected);
            counts.Add($"{HDFullPlaybackSelection.Label(language)}: {players.Count} de {detected} enlaces compatibles");
            options.AddRange(players.Select(url => CuevanaMediaSource.ToPlayback(url, language)));
        }
        return new(episodeUrl, options, string.Join(" · ", counts));
    }

    internal static bool MatchesEpisode(string html, string title, SourceEpisode episode)
    {
        var metadata = HDFullHtml.Tags(HDFullHtml.VisibleMarkup(html), "meta")
            .FirstOrDefault(tag => tag.GetValueOrDefault("property") == "og:title")?.GetValueOrDefault("content");
        var match = Regex.Match(metadata ?? "", @"^Episodio\s+(?<season>\d+)x(?<number>\d+)\s+“(?<title>[^”]+)”",
            RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups["season"].Value, out var season) && season == episode.Season &&
            int.TryParse(match.Groups["number"].Value, out var number) && number == episode.Number &&
            Normalize(match.Groups["title"].Value) == Normalize(title);
    }

    internal static IEnumerable<Uri> FindMovieLinks(string html) =>
        FindLinks(html).Where(url => Regex.IsMatch(url.AbsolutePath, @"^/pelicula/[a-z0-9-]+/?$", RegexOptions.IgnoreCase));

    private static IEnumerable<Uri> FindSeriesLinks(string html) =>
        FindLinks(html).Where(url => Regex.IsMatch(url.AbsolutePath, @"^/serie/[a-z0-9-]+/?$", RegexOptions.IgnoreCase));

    private static IEnumerable<Uri> FindLinks(string html) =>
        HDFullHtml.Tags(HDFullHtml.VisibleMarkup(html), "a")
            .Select(tag => tag.GetValueOrDefault("href"))
            .Where(href => !string.IsNullOrWhiteSpace(href))
            .Select(href => Uri.TryCreate(Origin, href, out var url) && IsCuevanaOrigin(url)
                    ? new Uri(url.GetLeftPart(UriPartial.Path)) : null)
            .OfType<Uri>().Distinct();

    internal static bool MatchesMovie(string html, IEnumerable<string> titles, string year)
    {
        var title = HDFullHtml.Tags(HDFullHtml.VisibleMarkup(html), "meta")
            .FirstOrDefault(tag => tag.GetValueOrDefault("property") == "og:title")?.GetValueOrDefault("content");
        var match = MovieTitle.Match(title ?? "");
        return match.Success && match.Groups["year"].Value == year &&
            titles.Any(value => Normalize(value) == Normalize(match.Groups["title"].Value));
    }

    internal static IReadOnlyList<Uri> SelectPlayers(string html, string language, CuevanaLinkResolver resolver) =>
        SelectPlayers(html, language, resolver, out _);

    private static IReadOnlyList<Uri> SelectPlayers(string html, string language, CuevanaLinkResolver resolver, out int detected)
    {
        detected = 0;
        var label = LanguageLabel(language);
        var markup = HDFullHtml.VisibleMarkup(html);
        var groups = LanguageGroup.Matches(markup);
        var players = new List<Uri>();
        for (var index = 0; index < groups.Count; index++)
        {
            var end = index + 1 < groups.Count ? groups[index + 1].Index : markup.Length;
            var group = markup[groups[index].Index..end];
            var title = LanguageTitle.Match(group);
            if (!title.Success)
                continue;
            var groupLabel = Normalize(title.Groups["label"].Value);
            if (groupLabel != Normalize(label) && !(language == "en-US" &&
                groupLabel is "multilenguaje" or "multilenguajecc"))
                continue;

            foreach (var tag in HDFullHtml.Tags(group, "li"))
            {
                if (!tag.TryGetValue("data-server", out var link))
                    continue;
                detected++;
                if (Uri.TryCreate(link, UriKind.Absolute, out var gateway) && resolver.Resolve(gateway) is { } player)
                    players.Add(player);
            }
        }
        return players.Distinct().ToArray();
    }

    internal static string LanguageLabel(string language) => language switch
    {
        "es-MX" => "Latino",
        "en-US" => "Subtitulado",
        _ => "Castellano"
    };

    private static string Normalize(string text) => string.Concat(text.Normalize(NormalizationForm.FormD)
        .Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));
}

internal sealed class CuevanaRequestException(string message, System.Net.HttpStatusCode? statusCode = null) : Exception(message)
{
    internal System.Net.HttpStatusCode? StatusCode { get; } = statusCode;
}
