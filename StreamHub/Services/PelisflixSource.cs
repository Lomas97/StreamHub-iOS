using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace StreamHub.Services;

internal sealed class PelisflixSource(HttpClient client, IConfiguration configuration)
    : PublicCatalogSource(client, "https://pelisflix1.cfd/", configuration)
{
    public override string Id => "pelisflix";
    public override string Name => "Pelisflix";
    public override bool Supports(string mediaType) => Enabled && mediaType is "movie" or "tv";

    protected override Uri SearchUri(string title) => new(QueryHelpers.AddQueryString(Origin.AbsoluteUri, "s", title));

    protected override IEnumerable<SourceMatch> ParseSearch(string html, SourceQuery query)
    {
        foreach (var row in Elements(html, "li"))
        {
            if (!Regex.IsMatch(Attribute(row, "li", "class"), @"\Apost-\d+\b") ||
                CatalogUri(Attribute(row, "a", "href")) is not { } page ||
                page.AbsolutePath.Contains("serie", StringComparison.OrdinalIgnoreCase) != (query.MediaType == "tv"))
                continue;

            var year = Regex.Match(TextOf(row, "h2"), @"\b\d{4}\b").Value;
            var date = Regex.Match(row, """<\w+\b[^>]*\bclass\s*=\s*["'][^"']*\bDate\b[^"']*["'][^>]*>\s*(?<year>\d{4})""",
                RegexOptions.IgnoreCase);
            if (date.Success)
                year = date.Groups["year"].Value;
            var title = TextOf(row, "h2");
            if (year.Length > 0)
                title = title.Replace($"({year})", "").Trim();
            if (year == query.Year && TitleMatches(title, query))
                yield return new(title, year, page.AbsoluteUri, []);
        }
    }

    public override async Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        if (CatalogUri(match.Locator) is not { } page)
            return new(null, []);
        var html = await ReadAsync(page, ct);
        if (episode is not null)
        {
            var season = Elements(html, "section").FirstOrDefault(row =>
                HDFullHtml.Tags(row, "section").FirstOrDefault() is { } tag && HasClass(tag, "SeasonBx") &&
                int.TryParse(TextOf(row, "span"), out var number) && number == episode.Season);
            if (season is null || CatalogUri(Attribute(season, "a", "href")) is not { } seasonPage)
                return new(page, [], "Pelisflix no publicó el enlace a la temporada.");

            html = await ReadAsync(seasonPage, ct);
            var row = Elements(html, "tr").FirstOrDefault(item =>
                HDFullHtml.Tags(item, "tr").FirstOrDefault() is { } tag && HasClass(tag, "Viewed") &&
                int.TryParse(ClassText(item, "span", "Num"), out var number) && number == episode.Number);
            if (row is null || CatalogUri(Attribute(row, "a", "href")) is not { } episodePage)
                return new(seasonPage, [], "Pelisflix no publicó el enlace al episodio.");

            page = episodePage;
            html = await ReadAsync(page, ct);
        }

        var sources = PublishedPlayers(html);
        return new(page, sources, sources.Count == 0 ? "Pelisflix no publicó inserciones autorizadas con idioma identificado." : null);
    }

    internal static IReadOnlyList<PlaybackSource> PublishedPlayers(string html)
    {
        var options = new List<PlaybackSource>();
        foreach (var row in Elements(html, "li"))
        {
            var label = HDFullHtml.Text(row);
            var language = Regex.Match(label, @"\b(LATINO|CASTELLANO|SUBTITULADO)\b", RegexOptions.IgnoreCase)
                .Value.ToUpperInvariant() switch
                {
                    "LATINO" => "es-MX",
                    "CASTELLANO" => "es-ES",
                    "SUBTITULADO" => "en-US",
                    _ => null
                };
            var encoded = Attribute(row, "div", "data-url");
            if (language is null || encoded.Length is 0 or > 2048)
                continue;
            var bytes = new byte[encoded.Length];
            if (!Convert.TryFromBase64String(encoded, bytes, out var count) ||
                !CuevanaLinkResolver.TryPlayer(Encoding.UTF8.GetString(bytes, 0, count), out var url))
                continue;

            options.Add(new(url, PlaybackMode.Embed, url!.IdnHost,
                language == "en-US" ? null : CuevanaMovieService.LanguageLabel(language),
                language == "en-US" ? "Español" : null, null, LanguageCode: language));
        }
        return options.DistinctBy(option => (option.Url, option.LanguageCode)).ToArray();
    }

    private static IEnumerable<string> Elements(string html, string tag) =>
        Regex.Matches(html, $@"<{tag}\b[^>]*>(?:(?!<{tag}\b).)*?</{tag}\s*>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline).Select(match => match.Value);
}
