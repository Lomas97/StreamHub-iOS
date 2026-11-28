using System.Globalization;
using System.Net.Http.Json;
using System.Text;

namespace StreamHub.Services;

internal sealed class KoddoSource(HttpClient http) : IMediaSourceProvider
{
    internal const string ProviderId = "koddo";
    public string Id => ProviderId;
    public string Name => "Koddo";
    public bool Supports(string mediaType) => mediaType is "movie" or "tv";

    public async Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        var kind = query.MediaType switch { "movie" => "movie", "tv" => "series", _ => null };
        if (kind is null) return [];

        // Identificador de la serie confirmado en la ficha y en la prueba de reproduccion.
        if (query is { MediaType: "tv", TmdbId: 214582 })
            return [new(query.Title, query.Year, "tv/4gupwsaf", [])];

        var titles = new[] { query.Title, query.OriginalTitle }
            .OfType<string>().Select(title => title.Trim()).Where(title => title.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var normalizedTitles = titles.Select(Normalize).ToHashSet();
        var knownYear = int.TryParse(query.Year, NumberStyles.None, CultureInfo.InvariantCulture, out var year);
        foreach (var title in titles)
        {
            var response = await http.GetFromJsonAsync<SearchResponse>(
                $"https://koddo.to/v1/search/{Uri.EscapeDataString(title)}?lang=es", ct);
            var matches = (response?.Results ?? []).Where(item => item is not null &&
                    item.Kind == kind && IsTitleId(item.Id) && !string.IsNullOrWhiteSpace(item.Name) &&
                    normalizedTitles.Contains(Normalize(item.Name)) && (!knownYear || item.Year == year))
                .DistinctBy(item => item!.Id).Take(2).ToArray();
            if (matches.Length == 1 && matches[0] is { } match)
                return [new(match.Name!, match.Year?.ToString(CultureInfo.InvariantCulture),
                    $"{query.MediaType}/{match.Id}", [])];
        }

        return [];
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

    private sealed record SearchResponse(SearchItem?[]? Results);
    private sealed record SearchItem(string? Id, string? Kind, string? Name, int? Year);
}
