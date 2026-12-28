using System.Globalization;
using System.Text;
using System.Text.Json;

namespace StreamHub.Services;

/// <summary>
/// LaMovie (lamovie.org): catálogo en español latino. Su propia web consulta una API JSON pública (búsqueda, lista de
/// episodios y reproductores publicados); aquí se usan los mismos datos que muestra la página, sin tocar nada protegido.
/// </summary>
internal sealed class LaMovieSource(HttpClient http) : IMediaSourceProvider
{
    internal const string ProviderId = "lamovie";
    internal const string ApiHost = "lamovie.org";
    private const string Api = "https://lamovie.org/wp-api/v1/";
    public string Id => ProviderId;
    public string Name => "LaMovie";
    public bool SearchesByTitle => true;
    public bool Supports(string mediaType) => mediaType is "movie" or "tv";

    public async Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        var wanted = query.MediaType == "movie" ? new[] { "movies" } : new[] { "tvshows", "animes" };
        var titles = query.SearchTitles();
        var normalized = titles.Select(Normalize).Where(title => title.Length > 0).ToHashSet();
        _ = int.TryParse(query.Year, NumberStyles.None, CultureInfo.InvariantCulture, out var year);

        foreach (var term in titles.Take(3))
        {
            ct.ThrowIfCancellationRequested();
            using var document = await GetAsync($"search?postType=any&q={Uri.EscapeDataString(term)}&postsPerPage=12", ct);
            if (document is null || !document.RootElement.TryGetProperty("data", out var data) ||
                !data.TryGetProperty("posts", out var posts) || posts.ValueKind != JsonValueKind.Array)
                continue;

            var candidates = new List<(string Id, string Type, string Title, int Year, bool Exact)>();
            foreach (var post in posts.EnumerateArray())
            {
                var type = Text(post, "type");
                var id = Text(post, "_id");
                if (!wanted.Contains(type) || id.Length == 0 || !id.All(char.IsAsciiDigit)) continue;
                var original = Normalize(Text(post, "original_title"));
                var local = Normalize(StripYear(Text(post, "title")));
                var exact = normalized.Contains(original) || normalized.Contains(local);
                if (!exact) continue;
                var postYear = int.TryParse(Text(post, "release_date").Split('-')[0], NumberStyles.None,
                    CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
                // Series: el año de la ficha es el del estreno; películas: se admite ±1 por diferencias de calendario.
                if (year > 0 && postYear > 0 && Math.Abs(postYear - year) > (query.MediaType == "movie" ? 1 : 0)) continue;
                candidates.Add((id, type, StripYear(Text(post, "title")), postYear, true));
            }

            if (candidates.Count > 0)
            {
                var best = candidates.OrderBy(item => item.Year == year ? 0 : 1).First();
                return [new(best.Title, best.Year > 0 ? best.Year.ToString(CultureInfo.InvariantCulture) : query.Year,
                    (query.MediaType == "movie" ? "movie:" : "tv:") + best.Id, [])];
            }
        }
        return [];
    }

    public async Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        if (match.Locator?.Split(':') is not [var kind, var id] || id.Length == 0 || !id.All(char.IsAsciiDigit))
            return new(null, []);
        if ((kind == "movie") != (episode is null)) return new(null, []);

        var postId = id;
        if (episode is not null)
        {
            if (episode.Season < 0 || episode.Number <= 0) return new(null, []);
            var found = await FindEpisodeAsync(id, episode, ct);
            if (found is null) return new(null, [], "LaMovie no publica ese episodio.");
            postId = found;
        }

        using var document = await GetAsync($"player?postId={postId}&demo=0", ct);
        if (document is null || !document.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("embeds", out var embeds) || embeds.ValueKind != JsonValueKind.Array)
            return new(null, [], "LaMovie no devolvió reproductores.");

        var options = Players(embeds);
        return new(null, options, options.Count == 0 ? "LaMovie no publicó reproductores para este título." : null);
    }

    internal static IReadOnlyList<PlaybackSource> Players(JsonElement embeds)
    {
        var options = new List<PlaybackSource>();
        foreach (var embed in embeds.EnumerateArray())
        {
            if (Text(embed, "medium") is not ("embed" or "")) continue;
            if (!Uri.TryCreate(Text(embed, "url"), UriKind.Absolute, out var url) || !IsPublicHttps(url)) continue;

            var language = Text(embed, "language");
            var quality = Text(embed, "quality");
            var subtitled = embed.TryGetProperty("subtitle", out var sub) && sub.ValueKind == JsonValueKind.True;
            var (code, audio, subtitles) = Language(language, subtitled);
            options.Add(new(url, PlaybackMode.Embed, "LaMovie · " + url.IdnHost, audio, subtitles,
                quality.Length > 0 ? quality : null, Sandbox: false, LanguageCode: code, SourceId: ProviderId));
        }
        return options.DistinctBy(option => (option.Url, option.LanguageCode)).ToArray();
    }

    internal static (string? Code, string? Audio, string? Subtitles) Language(string raw, bool subtitled)
    {
        var text = Normalize(raw);
        if (text.Contains("latino")) return ("es-MX", "Latino", null);
        if (text.Contains("castellano") || text.Contains("espana") || text == "espanol") return ("es-ES", "Castellano", null);
        if (subtitled || text.Contains("subtitulado") || text.StartsWith("sub", StringComparison.Ordinal))
            return ("en-US", null, "Español");
        return (null, raw.Length > 0 ? raw : null, null);
    }

    private async Task<string?> FindEpisodeAsync(string showId, SourceEpisode episode, CancellationToken ct)
    {
        for (var page = 1; page <= 4; page++)
        {
            using var document = await GetAsync(FormattableString.Invariant(
                $"single/episodes/list?_id={showId}&season={episode.Season}&page={page}&postsPerPage=100"), ct);
            if (document is null || !document.RootElement.TryGetProperty("data", out var data) ||
                !data.TryGetProperty("posts", out var posts) || posts.ValueKind != JsonValueKind.Array) return null;
            foreach (var post in posts.EnumerateArray())
                if (Number(post, "season_number") == episode.Season && Number(post, "episode_number") == episode.Number)
                {
                    var id = Text(post, "_id");
                    return id.Length > 0 && id.All(char.IsAsciiDigit) ? id : null;
                }
            var last = data.TryGetProperty("pagination", out var pagination) ? Number(pagination, "last_page") : 1;
            if (page >= last) return null;
        }
        return null;
    }

    private async Task<JsonDocument?> GetAsync(string path, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Api + path);
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode ||
                !string.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                return null;
            await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, ct);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        }
        catch (HttpRequestException) { return null; }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    internal static bool IsPublicHttps(Uri url) =>
        url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort && url.UserInfo.Length == 0 &&
        url.HostNameType == UriHostNameType.Dns && url.IdnHost.Contains('.') &&
        !url.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
        !url.IdnHost.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) && url.AbsoluteUri.Length <= 512;

    internal static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            _ => ""
        } : "";

    private static int Number(JsonElement element, string name) =>
        int.TryParse(Text(element, name), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;

    private static string StripYear(string title) =>
        System.Text.RegularExpressions.Regex.Replace(title, @"\s*\(\d{4}\)\s*$", "").Trim();

    private static string Normalize(string value) => string.Concat(
        value.Normalize(NormalizationForm.FormD).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));
}
