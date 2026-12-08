using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreamHub.Services;

internal sealed class DoramasflixSource(HttpClient client, ILogger<DoramasflixSource>? logger = null,
    IHttpClientFactory? clients = null, ITmdbClient? tmdb = null) : IMediaSourceProvider
{
    internal const string ProviderId = "doramasflix";
    internal const string ApiHost = "sv7.fluxcedene.net";
    internal const string WebHost = "doramasflix.io";
    private const string WebLocator = "web:";
    public string Id => ProviderId;
    public string Name => "Doramasflix";
    public bool Supports(string mediaType) => mediaType is "movie" or "tv";

    internal static bool Applies(SourceQuery query) => query.Language == "en-US" &&
        query.OriginalLanguage is { Length: > 0 } original &&
        !original.Split('-', 2)[0].Equals("en", StringComparison.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct)
    {
        if (!Supports(query.MediaType) || !Applies(query))
            return [];

        string? englishTitle = null;
        if (query.MediaType == "tv" && query.TmdbId is { } tmdbId && tmdb is not null)
        {
            try
            {
                englishTitle = (await tmdb.GetDetailAsync("tv", tmdbId, "en-US", ct))?.DisplayTitle;
            }
            catch (TmdbException)
            {
                logger?.LogWarning("Doramasflix no pudo consultar el título alternativo en el catálogo.");
            }
        }

        var titles = new[] { englishTitle, query.Title, query.OriginalTitle }.OfType<string>()
            .Where(title => !string.IsNullOrWhiteSpace(title)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (query.MediaType == "tv" && clients is not null)
        {
            return titles.Select(title => (Title: title, Slug: EpisodeSlug(title)))
                .Where(item => item.Slug.Length > 0)
                .DistinctBy(item => item.Slug)
                .Select(item => new SourceMatch(item.Title, query.Year, WebLocator + item.Slug, [])).ToArray();
        }
        var field = query.MediaType == "tv" ? "searchDorama" : "searchMovie";
        foreach (var title in titles)
        {
            var data = await ReadAsync("searchAll", new { input = title },
                """
                query searchAll($input: String!) {
                  searchDorama(input: $input, limit: 5) { _id slug name name_es }
                  searchMovie(input: $input, limit: 5) { _id slug name name_es }
                }
                """, ct);
            var matches = Items(data, field).Where(item => titles.Any(candidate =>
                    Normalize(candidate) == Normalize(Text(item, "name")) ||
                    Normalize(candidate) == Normalize(Text(item, "name_es"))))
                .Select(item => Text(item, query.MediaType == "tv" ? "slug" : "_id"))
                .Where(id => id.Length > 0).Distinct().ToArray();
            logger?.LogInformation("Doramasflix {Field}: {Count} coincidencias exactas.", field, matches.Length);
            if (matches.Length > 1)
                throw new InvalidDataException("Doramasflix devolvió varias fichas con el mismo título.");
            if (matches.Length == 1)
                return [new(title, null, matches[0], [])];
        }
        return [];
    }

    public async Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        if (match.Locator is not { Length: > 0 } id)
            return new(null, []);
        if (id.StartsWith(WebLocator, StringComparison.Ordinal) && episode is not null && clients is not null)
            return await ReadEpisodePageAsync(match.Title, id[WebLocator.Length..], episode, ct);
        if (episode is not null)
        {
            var season = await ReadAsync("detailSeasonExtra", new { slug = id, season_number = episode.Season },
                """
                query detailSeasonExtra($slug: String!, $season_number: Int!) {
                  listEpisodes(sort: NUMBER_ASC, filter: {serie_slug: $slug, season_number: $season_number}) {
                    _id season_number episode_number
                  }
                }
                """, ct);
            var episodes = Items(season, "listEpisodes").Where(item =>
                    Number(item, "season_number") == episode.Season && Number(item, "episode_number") == episode.Number)
                .Select(item => Text(item, "_id")).Where(value => value.Length > 0).Distinct().ToArray();
            logger?.LogInformation("Doramasflix temporada {Season}, episodio {Episode}: {Count} coincidencias.",
                episode.Season, episode.Number, episodes.Length);
            if (episodes.Length != 1)
                return new(null, [], "Doramasflix no identificó de forma inequívoca el episodio.");
            id = episodes[0];
        }

        var links = await ReadAsync("listProblemsItem", new { problem_id = id },
            """
            query listProblemsItem($problem_id: ID!) {
              listProblems(filter: {problem_id: $problem_id}) { server { link lang } }
            }
            """, ct);
        var languages = await ReadAsync("listLanguages", new { },
            "query listLanguages { listLanguages { name code_flix } }", ct);
        var vose = Items(languages, "listLanguages")
            .Where(item => IsVose(Text(item, "name")))
            .Select(item => Text(item, "code_flix")).Where(code => code.Length > 0).ToHashSet();
        var servers = Items(links, "listProblems")
            .Where(item => item.TryGetProperty("server", out var server) && server.ValueKind == JsonValueKind.Object)
            .Select(item => item.GetProperty("server")).ToArray();
        var subtitled = servers.Where(item => vose.Contains(Text(item, "lang")) || IsVose(Text(item, "lang"))).ToArray();
        var players = subtitled
            .Select(item => Uri.TryCreate(Text(item, "link"), UriKind.Absolute, out var url) ? url : null)
            .OfType<Uri>().Where(IsAllowed).Distinct().Select(url => new PlaybackSource(
                url, PlaybackMode.Embed, Name, null, "Español", null, LanguageCode: "en-US", SourceId: ProviderId)).ToArray();

        logger?.LogInformation("Doramasflix: {Servers} enlaces, {Vose} identificados como VOSE y {Compatible} compatibles.",
            servers.Length, subtitled.Length, players.Length);
        return new(null, players, players.Length == 0 ?
            $"Doramasflix devolvió {servers.Length} enlaces, {subtitled.Length} identificados como VOSE y ninguno compatible." : null);
    }

    private async Task<SourcePlayback> ReadEpisodePageAsync(string title, string slug, SourceEpisode episode, CancellationToken ct)
    {
        if (!Regex.IsMatch(slug, @"\A[a-z0-9]+(?:-[a-z0-9]+)*\z") || episode.Season < 1 || episode.Number < 1)
            return new(null, []);
        var page = new Uri($"https://{WebHost}/capitulos/{slug}-{episode.Season}x{episode.Number}");
        using var web = clients!.CreateClient(WebHost);
        using var response = await web.GetAsync(page, HttpCompletionOption.ResponseHeadersRead, ct);
        logger?.LogInformation("Doramasflix ficha de episodio {Season}x{Episode}: HTTP {Status}.",
            episode.Season, episode.Number, (int)response.StatusCode);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return new(page, [], "Doramasflix no publicó la ficha del episodio solicitado.");
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, ct);
        var options = ParseEpisodePage(await response.Content.ReadAsStringAsync(ct), title, slug, episode);
        logger?.LogInformation("Doramasflix ficha {Season}x{Episode}: {Count} inserciones con subtítulos en español.",
            episode.Season, episode.Number, options.Count);
        return new(page, options, options.Count == 0 ? "La ficha de Doramasflix no publicó enlaces VOSE compatibles." : null);
    }

    internal static IReadOnlyList<PlaybackSource> ParseEpisodePage(string html, string title, string slug, SourceEpisode requested)
    {
        var records = new StringBuilder();
        foreach (Match script in Regex.Matches(html, """<script(?:\s[^>]*)?>\s*self\.__next_f\.push\((\[1,.*?)\)\s*</script>""",
                     RegexOptions.Singleline | RegexOptions.CultureInvariant))
        {
            using var json = JsonDocument.Parse(script.Groups[1].Value);
            if (json.RootElement.GetArrayLength() == 2 && json.RootElement[1].ValueKind == JsonValueKind.String)
                records.Append(json.RootElement[1].GetString());
        }

        foreach (var record in records.ToString().Split('\n'))
        {
            var separator = record.IndexOf(':');
            if (separator < 1 || !record.Contains("\"initialLinks\"", StringComparison.Ordinal) ||
                separator + 1 >= record.Length || record[separator + 1] != '[')
                continue;

            using var data = JsonDocument.Parse(record[(separator + 1)..]);
            var row = data.RootElement;
            if (row.GetArrayLength() < 4 || row[3].ValueKind != JsonValueKind.Object ||
                !row[3].TryGetProperty("episode", out var episode) || episode.ValueKind != JsonValueKind.Object ||
                Text(episode, "serie_slug") != slug || Number(episode, "season_number") != requested.Season ||
                Number(episode, "episode_number") != requested.Number ||
                Normalize(Text(episode, "name")) != Normalize($"{title} {requested.Season}x{requested.Number}"))
                continue;

            return Items(row[3], "initialLinks").Where(item =>
                    item.TryGetProperty("subtitles", out var subtitles) && subtitles.ValueKind == JsonValueKind.Array &&
                    subtitles.EnumerateArray().Any(track => track.ValueKind == JsonValueKind.Object &&
                        Text(track, "language_code") == "es"))
                .Select(item => Uri.TryCreate(Text(item, "link"), UriKind.Absolute, out var url) ? url : null)
                .OfType<Uri>().Where(url => IsAllowed(url) || IsPublishedEmbed(url)).Distinct()
                .Select(url => new PlaybackSource(url, PlaybackMode.Embed, "Doramasflix",
                    null, "Español", null, LanguageCode: "en-US", SourceId: ProviderId)).ToArray();
        }
        return [];
    }

    private static string EpisodeSlug(string title)
    {
        var plain = string.Concat(title.Normalize(NormalizationForm.FormD)
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark));
        return Regex.Replace(plain.ToLowerInvariant().Replace("'", "").Replace("’", ""), "[^a-z0-9]+", "-").Trim('-');
    }

    private static bool IsPublishedEmbed(Uri url) =>
        url.Scheme == Uri.UriSchemeHttps && url.IdnHost == "embedshortener.co" && url.IsDefaultPort &&
        url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 &&
        url.AbsolutePath.Length <= 2048 &&
        Regex.IsMatch(url.AbsolutePath, @"\A/e/[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\z");

    private async Task<JsonElement> ReadAsync(string operationName, object variables, string query, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{ApiHost}/graphql")
        {
            Content = JsonContent.Create(new { operationName, variables, query })
        };
        request.Headers.Referrer = new("https://doramasflix.co/");
        logger?.LogInformation("Doramasflix consultando {Operation} en {Host}.", operationName, ApiHost);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        logger?.LogInformation("Doramasflix {Operation}: HTTP {Status}.", operationName, (int)response.StatusCode);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, ct);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (json.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array &&
            errors.GetArrayLength() > 0 || !json.RootElement.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"Doramasflix devolvió una respuesta GraphQL inesperada en {operationName}.");
        return data.Clone();
    }

    private static IEnumerable<JsonElement> Items(JsonElement data, string name)
    {
        if (!data.TryGetProperty(name, out var items) || items.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"Doramasflix no devolvió la lista {name}.");
        return items.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object);
    }

    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number
            ? value.ToString() : "";

    private static int Number(JsonElement item, string name) =>
        int.TryParse(Text(item, name), CultureInfo.InvariantCulture, out var number) ? number : -1;

    private static string Normalize(string value) => string.Concat(value.Normalize(NormalizationForm.FormD)
        .Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));

    private static bool IsVose(string label) => Normalize(label) is
        "vose" or "subtitulado" or "subtituloespanol" or "subtitulosespanol" or "subtituladoenespanol";

    private static bool IsAllowed(Uri url) =>
        url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort && url.UserInfo.Length == 0 &&
        url.Fragment.Length == 0 && (CuevanaLinkResolver.TryPlayer(url.AbsoluteUri, out _) ||
            HDFullPlaybackParser.IsAllowedEmbed(url, AuthorizedEmbeds));

    private static readonly Dictionary<string, string> AuthorizedEmbeds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["uqload.io"] = "/embed-",
        ["streamtape.com"] = "/e/"
    };
}
