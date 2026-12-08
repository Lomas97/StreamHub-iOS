using System.Net;
using System.Text.RegularExpressions;
using StreamHub.Models;

namespace StreamHub.Services;

internal static class HDFullHtml
{
    private const RegexOptions HtmlOptions = RegexOptions.IgnoreCase | RegexOptions.Singleline;
    private const string TagAttributes = """(?:[^<>"']|"[^"]*"|'[^']*')*""";
    private static readonly Regex Attribute = new(
        """(?<name>[^\s=/<>"']+)\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)'|(?<value>[^\s>]+))""", HtmlOptions);
    private static readonly Regex Card = new(
        $"""<div\b(?<attrs>{TagAttributes})>""", HtmlOptions);
    private static readonly Regex TitleLink = new(
        $"""<h[1-6]\b{TagAttributes}>\s*<a\b(?<attrs>{TagAttributes})>(?<body>.*?)</a\s*>""", HtmlOptions);
    private static readonly Regex CatalogueLink = new(
        $"""<a\b(?<attrs>{TagAttributes})>(?<body>.*?)</a\s*>""", HtmlOptions);
    private static readonly Regex EmptyResults = new(
        @"no se (?:han )?encontr(?:aron|ado) (?:resultados|coincidencias)|sin resultados|ning[uú]n resultado|no (?:hay|hubo) resultados|no results found",
        HtmlOptions);
    private static readonly Regex YearSuffix = new(@"(?:\s*\((?<year>(?:18|19|20)\d{2})\)|\s*\[(?<year>(?:18|19|20)\d{2})\]|\s+[\u00b7\u2013\u2014-]\s+(?<year>(?:18|19|20)\d{2}))\s*$");
    private static readonly Regex NonMarkup = new(@"<!--.*?-->|<(script|style|template|noscript)\b[^>]*>.*?</\1\s*>", HtmlOptions);

    private static readonly Regex MarkupTag = new(
        $"""<(?<end>/)?(?<tag>[a-z][a-z0-9:-]*)(?=[\s/>])(?<attrs>{TagAttributes})>""", HtmlOptions);

    internal static IEnumerable<(string Name, bool Closing, Dictionary<string, string> Attributes)> Elements(string html) =>
        MarkupTag.Matches(VisibleMarkup(html)).Select(match =>
            (match.Groups["tag"].Value.ToLowerInvariant(), match.Groups["end"].Success,
                Attributes(match.Groups["attrs"].Value)));

    private static Dictionary<string, string> Attributes(string raw)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Attribute.Matches(raw))
            values.TryAdd(match.Groups["name"].Value, WebUtility.HtmlDecode(match.Groups["value"].Value));
        return values;
    }

    internal static IEnumerable<Dictionary<string, string>> Tags(string html, string tag) =>
        Regex.Matches(html, $"""<{tag}\b(?<attrs>{TagAttributes})>""", HtmlOptions)
            .Select(match => Attributes(match.Groups["attrs"].Value));

    internal static string? Csrf(string html) => Tags(html, "input")
        .FirstOrDefault(attributes => attributes.GetValueOrDefault("name") == "__csrf_magic")
        ?.GetValueOrDefault("value");

    internal static string VisibleMarkup(string html) => NonMarkup.Replace(html, string.Empty);

    internal static string Text(string html) => WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]*>", " ")).Trim();

    internal static bool TryCatalogueLink(Uri page, string? href, out Uri url, out string mediaType)
    {
        url = null!;
        mediaType = "";
        if (string.IsNullOrWhiteSpace(href) || !Uri.TryCreate(page, href, out var candidate) ||
            candidate.Host != page.Host || !HDFullDomainProvider.IsCatalogueOrigin(candidate))
            return false;
        var path = candidate.AbsolutePath.Trim('/').Split('/');
        if (path.Length != 2 || path[0] is not ("pelicula" or "serie"))
            return false;

        url = new Uri(candidate.GetLeftPart(UriPartial.Path));
        mediaType = path[0] == "serie" ? "tv" : "movie";
        return true;
    }

    internal static IReadOnlyList<HDFullMatch>? ParseSearch(string markup, Uri page)
    {
        var cards = Card.Matches(markup).Where(match =>
            Attributes(match.Groups["attrs"].Value).GetValueOrDefault("class", "")
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains("span-6")).ToArray();
        var results = new List<HDFullMatch>();
        for (var index = 0; index < cards.Length; index++)
        {
            var end = index + 1 < cards.Length ? cards[index + 1].Index : markup.Length;
            var card = markup[cards[index].Index..end];
            foreach (Match link in TitleLink.Matches(card))
            {
                if (ParseSearchLink(link, page, card) is { } result)
                    results.Add(result);
            }
        }

        if (results.Count > 0)
            return results.DistinctBy(result => result.Url).ToArray();
        if (EmptyResults.IsMatch(Regex.Replace(Text(markup), @"\s+", " ")))
            return [];

        // Los fragmentos con otra estructura pueden conservar el enlace a la ficha.
        var links = CatalogueLink.Matches(markup).Select(link => ParseSearchLink(link, page))
            .OfType<HDFullMatch>().DistinctBy(result => result.Url).ToArray();
        return links.Length > 0 ? links : null;
    }


    private static HDFullMatch? ParseSearchLink(Match link, Uri page, string? card = null)
    {
        var attributes = Attributes(link.Groups["attrs"].Value);
        if (!TryCatalogueLink(page, attributes.GetValueOrDefault("href"), out var url, out var mediaType))
            return null;

        var content = link.Groups["body"].Value;
        var visibleTitle = Text(content);
        var ownPoster = Tags(content, "img").FirstOrDefault();
        var metadataTitles = new[] { attributes.GetValueOrDefault("title"), attributes.GetValueOrDefault("aria-label"),
            ownPoster?.GetValueOrDefault("alt") };
        var visibleName = YearSuffix.Replace(visibleTitle, "").TrimEnd();
        var prefix = visibleName.EndsWith("...", StringComparison.Ordinal) ? visibleName[..^3].TrimEnd()
            : visibleName.EndsWith('…') ? visibleName[..^1].TrimEnd() : "";
        var completeTitle = prefix.Length == 0 ? null : metadataTitles
            .Select(value => value?.Trim())
            .FirstOrDefault(value => value is not null && value.Length > prefix.Length &&
                value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !value.EndsWith("...", StringComparison.Ordinal) &&
                !value.EndsWith('…'));
        var title = completeTitle ?? new[] { visibleTitle }.Concat(metadataTitles)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
        if (title is null)
            return null;

        var year = YearSuffix.Match(title).Groups["year"].Value;
        if (year.Length == 0)
            year = YearSuffix.Match(visibleTitle).Groups["year"].Value;
        if (year.Length == 0 && card is not null)
            year = Tags(card, "div").Select(tag => tag.GetValueOrDefault("data-year"))
                .FirstOrDefault(value => value is not null && Regex.IsMatch(value, @"^\d{4}$")) ?? "";

        var poster = ownPoster ?? (card is null ? null : Tags(card, "img").FirstOrDefault());
        var image = poster?.GetValueOrDefault("data-src") ?? poster?.GetValueOrDefault("src");
        var languages = attributes.GetValueOrDefault("data-langs");
        if (string.IsNullOrWhiteSpace(languages) && card is not null)
            languages = Tags(card, "a").Select(tag => tag.GetValueOrDefault("data-langs"))
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        return new(YearSuffix.Replace(title, ""), url.AbsoluteUri,
            !string.IsNullOrWhiteSpace(image) && Uri.TryCreate(page, image, out var imageUrl) &&
                HDFullDomainProvider.IsHttps(imageUrl) ? imageUrl.AbsoluteUri : null,
            languages ?? "", mediaType, year.Length == 0 ? null : year);
    }
}

