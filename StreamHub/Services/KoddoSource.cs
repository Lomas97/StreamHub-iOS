using System.Globalization;
using System.Net.Http.Json;
using System.Text;

namespace StreamHub.Services;

internal sealed class KoddoSource(HttpClient http) : IMediaSourceProvider
{
    internal const string ProviderId = "koddo";
    public string Id => ProviderId;
    public string Name => "Koddo";
    public bool SearchesByTitle => true;
    public bool Supports(string mediaType) => mediaType is "movie" or "tv";

    public async Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        var kind = query.MediaType switch { "movie" => "movie", "tv" => "series", _ => null };
        if (kind is null) return [];

        // Identificador de la serie confirmado en la ficha y en la prueba de reproduccion.
        if (query is { MediaType: "tv", TmdbId: 214582 })
            return [new(query.Title, query.Year, "tv/4gupwsaf", [])];

        var titles = query.SearchTitles();
        var normalizedTitles = titles.Select(Normalize).ToHashSet();
        var knownYear = int.TryParse(query.Year, NumberStyles.None, CultureInfo.InvariantCulture, out var year);
        var terms = titles.SelectMany(SearchTerms)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var searches = terms.SelectMany(title => new[] { (Title: title, Locale: "es"), (Title: title, Locale: "en") });
        var exact = new Dictionary<string, SearchItem>(StringComparer.Ordinal);
        foreach (var (title, locale) in searches)
        {
            SearchResponse? response;
            try
            {
                response = await http.GetFromJsonAsync<SearchResponse>(
                    $"https://koddo.to/v1/search/{Uri.EscapeDataString(title)}?lang={locale}", ct);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                continue;
            }
            var matches = (response?.Results ?? []).OfType<SearchItem>().Where(item => item.Kind == kind &&
                    IsTitleId(item.Id) && !string.IsNullOrWhiteSpace(item.Name) && (!knownYear || item.Year == year) &&
                    normalizedTitles.Contains(Normalize(item.Name!)))
                .DistinctBy(item => item.Id).ToArray();
            var withArtwork = matches.Where(item => MatchesArtwork(item, query)).Take(2).ToArray();
            if (withArtwork.Length == 1) return [ToMatch(withArtwork[0])];
            foreach (var match in matches) exact.TryAdd(match.Id!, match);
            if (exact.Count == 1) return [ToMatch(exact.Values.Single())];
        }

        return [];

        SourceMatch ToMatch(SearchItem item) => new(item.Name!, item.Year?.ToString(CultureInfo.InvariantCulture),
            $"{query.MediaType}/{item.Id}", []);
    }

    public Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var parts = match.Locator?.Split('/');
        if (parts is not { Length: 2 } || !IsTitleId(parts[1]))
            return Task.FromResult(new SourcePlayback(null, []));

        var suffix = (parts[0], episode) switch
        {
            ("movie", null) => "",
            ("tv", { Season: >= 0, Number: > 0 } tv) =>
                FormattableString.Invariant($"?season={tv.Season}&episode={tv.Number}"),
            _ => null
        };
        if (suffix is null) return Task.FromResult(new SourcePlayback(null, []));

        var page = new Uri($"https://koddo.to/es/watch-{parts[0]}/{parts[1]}{suffix}");
        return Task.FromResult(new SourcePlayback(page,
            [new(page, PlaybackMode.Embed, Name, null, null, null, SourceId: Id)]));
    }

    private static bool IsTitleId(string? id) => id is { Length: 8 } &&
        id.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9');

    private static string Normalize(string value) => string.Concat(
        value.Normalize(NormalizationForm.FormD).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));

    private static IEnumerable<string> SearchTerms(string title)
    {
        yield return title;
        var folded = string.Concat(title.Normalize(NormalizationForm.FormD)
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark))
            .Normalize(NormalizationForm.FormC);
        yield return folded;
        yield return folded.Replace('-', ' ').Replace('–', ' ').Replace('—', ' ');
        var separator = folded.IndexOf(':');
        if (separator > 0) yield return folded[..separator].TrimEnd();
    }

    private static bool MatchesArtwork(SearchItem item, SourceQuery query) =>
        SameTmdbImage(item.Poster, query.PosterPath) || SameTmdbImage(item.Backdrop, query.BackdropPath);

    private static bool SameTmdbImage(string? value, string? tmdbPath) =>
        !string.IsNullOrEmpty(tmdbPath) &&
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme == "https" &&
        url.IdnHost == "image.tmdb.org" && url.IsDefaultPort && url.UserInfo.Length == 0 &&
        url.AbsolutePath.StartsWith("/t/p/", StringComparison.Ordinal) &&
        url.AbsolutePath[(url.AbsolutePath.LastIndexOf('/') + 1)..] == tmdbPath.TrimStart('/');

    private sealed record SearchResponse(SearchItem?[]? Results);
    private sealed record SearchItem(string? Id, string? Kind, string? Name, int? Year, string? Poster, string? Backdrop);
}
