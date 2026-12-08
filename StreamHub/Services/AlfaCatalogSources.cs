using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace StreamHub.Services;

// Solo documentos y enlaces publicados por el sitio. Sin scripts, acortadores ni resolutores externos.
internal abstract class PublicCatalogSource(HttpClient client, string origin, IConfiguration configuration)
    : IMediaSourceProvider
{
    protected Uri Origin { get; } = new(origin);
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract bool Supports(string mediaType);
    protected abstract Uri SearchUri(string title);
    protected abstract IEnumerable<SourceMatch> ParseSearch(string html, SourceQuery query);
    public abstract Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct);

    public async Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        if (!Supports(query.MediaType) || !int.TryParse(query.Year, out _))
            return [];

        var matches = new List<SourceMatch>();
        foreach (var title in new[] { query.Title, query.OriginalTitle }.OfType<string>()
                     .Where(title => !string.IsNullOrWhiteSpace(title)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            matches.AddRange(ParseSearch(await ReadAsync(SearchUri(title), ct), query));
            if (matches.Count > 0)
                break;
        }
        return matches.DistinctBy(match => match.Locator).Take(5).ToArray();
    }

    protected bool Enabled => configuration.GetValue<bool>($"ExperimentalSources:{Id}");

    protected Uri? CatalogUri(string? href)
    {
        if (string.IsNullOrWhiteSpace(href) || !Uri.TryCreate(Origin, href, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.IdnHost != Origin.IdnHost ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            return null;
        return uri;
    }

    protected async Task<string> ReadAsync(Uri uri, CancellationToken ct)
    {
        for (var hop = 0; hop <= 3; hop++)
        {
            if (CatalogUri(uri.AbsoluteUri) is null)
                throw new HttpRequestException("La fuente redirigió fuera del sitio autorizado.");

            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 &&
                response.Headers.Location is { } location && Uri.TryCreate(uri, location, out var target))
            {
                uri = target;
                continue;
            }
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, ct);
            return HDFullHtml.VisibleMarkup(await response.Content.ReadAsStringAsync(ct));
        }
        throw new HttpRequestException("La fuente devolvió demasiadas redirecciones.");
    }

    protected static bool TitleMatches(string title, SourceQuery query) =>
        new[] { query.Title, query.OriginalTitle }.OfType<string>().Any(value => Normalize(value) == Normalize(title));

    protected static string Normalize(string value) => string.Concat(
        value.Normalize(NormalizationForm.FormD).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));

    protected static string ClassText(string html, string element, string cssClass)
    {
        var expression = $"""<{element}\b[^>]*\bclass\s*=\s*["'][^"']*\b{cssClass}\b[^"']*["'][^>]*>(?<text>.*?)</{element}\s*>""";
        return HDFullHtml.Text(Regex.Match(html, expression, RegexOptions.IgnoreCase | RegexOptions.Singleline).Groups["text"].Value);
    }

    protected static string Attribute(string html, string element, string name) =>
        HDFullHtml.Tags(html, element).Select(values => values.GetValueOrDefault(name)).OfType<string>().FirstOrDefault() ?? "";

    protected static bool HasClass(Dictionary<string, string> tag, string cssClass) =>
        (tag.GetValueOrDefault("class") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Contains(cssClass, StringComparer.OrdinalIgnoreCase);

    protected static string TextOf(string html, string element) =>
        HDFullHtml.Text(Regex.Match(html, $"""<{element}\b[^>]*>(?<text>.*?)</{element}\s*>""",
            RegexOptions.Singleline | RegexOptions.IgnoreCase).Groups["text"].Value);
}

internal sealed class EntrePeliculasSource(HttpClient client, IConfiguration configuration)
    : PublicCatalogSource(client, "https://entrepeliculasyseries.nz/", configuration)
{
    private static readonly Regex Post = new("""<article\b[^>]*>.*?</article\s*>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex SeasonBoundary = new(
        """<div\b[^>]*\bid\s*=\s*["']season-(?<index>\d+)["'][^>]*>""", RegexOptions.IgnoreCase);
    private static readonly Regex EpisodeCard = new(
        """<div\b[^>]*\bclass\s*=\s*["'][^"']*\bepisode-card\b[^"']*["'][^>]*>\s*(?<content><a\b.*?</a\s*>)""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);

    public override string Id => "entrepeliculasyseries";
    public override string Name => "EntrePelículasYSeries";
    public override bool Supports(string mediaType) => Enabled && mediaType is "movie" or "tv";

    protected override Uri SearchUri(string title) =>
        new(QueryHelpers.AddQueryString(new Uri(Origin, "search?page=1").AbsoluteUri, "s", title));

    protected override IEnumerable<SourceMatch> ParseSearch(string html, SourceQuery query)
    {
        var prefix = query.MediaType == "tv" ? "/serie/" : "/pelicula/";
        foreach (Match card in Post.Matches(html))
        {
            if (HDFullHtml.Tags(card.Value, "article").FirstOrDefault() is not { } article || !HasClass(article, "post"))
                continue;
            var url = CatalogUri(Attribute(card.Value, "a", "href"));
            var title = TextOf(card.Value, "h2");
            if (string.IsNullOrWhiteSpace(title))
                title = TextOf(card.Value, "h3");
            var year = ClassText(card.Value, "span", "tag");
            if (url?.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal) == true &&
                year == query.Year && TitleMatches(title, query))
                yield return new SourceMatch(title, year, url.AbsoluteUri, []);
        }
    }

    public override async Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        if (CatalogUri(match.Locator) is not { } page)
            return new(null, []);
        var html = await ReadAsync(page, ct);

        if (episode is { Season: > 0, Number: > 0 })
        {
            page = FindEpisode(html, episode);
            if (page is null)
                return new(null, [], "El episodio no aparece en la ficha.");
            html = await ReadAsync(page, ct);
        }
        else if (episode is not null)
            return new(null, []);

        return new(page, PublishedPlayers(html), "La ficha no ofrece un reproductor compatible con idioma identificado.");
    }

    private Uri? FindEpisode(string html, SourceEpisode episode)
    {
        var groups = SeasonBoundary.Matches(html);
        for (var i = 0; i < groups.Count; i++)
        {
            if (!int.TryParse(groups[i].Groups["index"].Value, out var index) || index + 1 != episode.Season)
                continue;

            var end = i + 1 < groups.Count ? groups[i + 1].Index : html.Length;
            foreach (Match card in EpisodeCard.Matches(html[groups[i].Index..end]))
            {
                var content = card.Groups["content"].Value;
                var number = Regex.Match(TextOf(content, "div"), @"\b\d+$").Value;
                if (int.TryParse(number, out var actual) && actual == episode.Number &&
                    CatalogUri(Attribute(content, "a", "href")) is { } link &&
                    link.AbsolutePath.StartsWith("/episodio/", StringComparison.Ordinal))
                    return link;
            }
        }
        return null;
    }

    internal static IReadOnlyList<PlaybackSource> PublishedPlayers(string html)
    {
        var players = new List<PlaybackSource>();
        foreach (var tag in HDFullHtml.Tags(html, "iframe"))
        {
            var language = tag.GetValueOrDefault("data-lang")?.ToUpperInvariant() switch
            {
                "CAST" or "1" => "es-ES",
                "LAT" or "0" => "es-MX",
                "VOSE" or "2" => "en-US",
                _ => null
            };
            if (language is null || !Uri.TryCreate(tag.GetValueOrDefault("src"), UriKind.Absolute, out var url) ||
                url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
                url.Fragment.Length != 0 || url.Query.Length != 0)
                continue;
            if (url.IdnHost == "uqload.io" &&
                Regex.IsMatch(url.AbsolutePath, @"^/embed-[a-zA-Z0-9_-]+\.html$"))
                players.Add(new(url, PlaybackMode.Embed, "Uqload", language == "en-US" ? null : "Español",
                    language == "en-US" ? "Español" : null, null, LanguageCode: language));
        }
        return players.DistinctBy(option => option.Url).ToArray();
    }
}

internal sealed class LegalmenteGratisSource(HttpClient client, IConfiguration configuration)
    : PublicCatalogSource(client, "https://legalmentegratis.com/", configuration)
{
    private static readonly Regex Post = new("""<article\b[^>]*>.*?</article\s*>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);

    public override string Id => "legalmentegratis";
    public override string Name => "Legalmente Gratis";
    public override bool Supports(string mediaType) => Enabled && mediaType == "movie";

    protected override Uri SearchUri(string title) => new(QueryHelpers.AddQueryString(Origin.AbsoluteUri, "s", title));

    protected override IEnumerable<SourceMatch> ParseSearch(string html, SourceQuery query)
    {
        foreach (Match card in Post.Matches(html))
        {
            var title = TextOf(card.Value, "h2");
            if (string.IsNullOrWhiteSpace(title))
                title = TextOf(card.Value, "h1");
            if (!TitleMatches(title, query) ||
                CatalogUri(Attribute(card.Value, "a", "href")) is not { } link ||
                !Regex.IsMatch(link.AbsolutePath, @"^/[a-z0-9-]+/?$", RegexOptions.IgnoreCase))
                continue;
            yield return new SourceMatch(title, query.Year, link.AbsoluteUri, []);
        }
    }

    public override async Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        if (episode is not null || CatalogUri(match.Locator) is not { } page)
            return new(null, []);
        var html = await ReadAsync(page, ct);
        return new(page, PublishedPlayers(html, match.Year), "No se encontró un vídeo con año e idioma confirmados.");
    }

    internal static IReadOnlyList<PlaybackSource> PublishedPlayers(string html, string? year)
    {
        // El año de estreno aparece en la introducción de la entrada, antes del texto de reproducción.
        var content = Regex.Match(html,
            """<div\b[^>]*\bclass\s*=\s*["'][^"']*\bentry-content\b[^"']*["'][^>]*>(?<body>.*?)(?:</article\s*>|\z)""",
            RegexOptions.Singleline | RegexOptions.IgnoreCase).Groups["body"].Value;
        var introduction = TextOf(content, "p");
        var release = Regex.Match(introduction, @"\b(?:18|19|20)\d{2}\b").Value;
        if (release.Length == 0 || release != year)
            return [];

        var players = new List<PlaybackSource>();
        foreach (Match iframe in Regex.Matches(content, @"<iframe\b[^>]*>", RegexOptions.IgnoreCase))
        {
            var preceding = TextOf(content[..iframe.Index], "strong");
            var description = Normalize(preceding);
            var language = description.Contains("subtitulad", StringComparison.Ordinal) ? "en-US" :
                description.Contains("espanol", StringComparison.Ordinal) ? "es-ES" : null;
            if (language is null || !description.StartsWith("ver", StringComparison.Ordinal) ||
                !Uri.TryCreate(Attribute(iframe.Value, "iframe", "src"), UriKind.Absolute, out var source) ||
                source.Scheme != Uri.UriSchemeHttps || !source.IsDefaultPort || source.UserInfo.Length != 0 ||
                source.IdnHost is not ("www.youtube.com" or "www.youtube-nocookie.com") ||
                !Regex.IsMatch(source.AbsolutePath, @"^/embed/[a-zA-Z0-9_-]{11}$"))
                continue;
            var url = new Uri("https://www.youtube-nocookie.com" + source.AbsolutePath);
            players.Add(new(url, PlaybackMode.Embed, "YouTube", language == "es-ES" ? "Español" : null,
                language == "en-US" ? "Español" : null, null, LanguageCode: language));
        }
        return players.DistinctBy(option => option.Url).ToArray();
    }
}
