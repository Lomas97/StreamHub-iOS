using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using StreamHub.Data;
using StreamHub.Models;

namespace StreamHub.Services;

public class TmdbException(string message, Exception? inner = null) : Exception(message, inner);

public class TmdbClient(HttpClient http, IMemoryCache cache, IOptions<TmdbOptions> options, ILogger<TmdbClient> logger,
    TmdbRequests requests, RemoteConfiguration? remote = null) : ITmdbClient
{
    private readonly TmdbOptions _opt = options.Value;

    private TimeSpan ConfigTtl => TimeSpan.FromHours(_opt.ConfigurationCacheHours);
    private TimeSpan ListTtl => TimeSpan.FromHours(_opt.ListCacheHours);
    private TimeSpan DetailTtl => TimeSpan.FromHours(_opt.DetailCacheHours);

    public Task<TmdbConfiguration> GetConfigurationAsync(CancellationToken ct = default) =>
        CachedAsync("cfg", ConfigTtl, c => GetAsync<TmdbConfiguration>("configuration", c), ct)!;

    public async Task<string> GetImageUrlAsync(string? path, string size = "w500", CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        try
        {
            var cfg = await GetConfigurationAsync(ct);
            return $"{cfg.Images.SecureBaseUrl}{size}{path}";
        }
        catch (TmdbException)
        {
            return $"https://image.tmdb.org/t/p/{size}{path}";
        }
    }

    public async Task<TmdbPage<MediaSummary>> GetTrendingAsync(string mediaType, string language, CancellationToken ct = default)
    {
        var type = mediaType is MediaTypes.Movie or MediaTypes.Tv ? mediaType : "all";
        var r = await CachedAsync($"trending:{type}:{language}", ListTtl,
            c => GetAsync<TmdbPage<MediaSummary>>($"trending/{type}/week?language={language}", c), ct);
        return r ?? TmdbPage<MediaSummary>.Empty;
    }

    public async Task<TmdbPage<MediaSummary>> DiscoverAsync(string mediaType, string language, string region,
        IEnumerable<int>? providerIds = null, int? genreId = null, int page = 1, string? extraQuery = null, CancellationToken ct = default)
    {
        var providers = providerIds is null ? "" : string.Join('|', providerIds.OrderBy(i => i));
        if (providers == ProviderCatalog.ShudderId.ToString(System.Globalization.CultureInfo.InvariantCulture))
            region = ProviderCatalog.RegionFor(ProviderCatalog.ShudderId, region);
        var url = $"discover/{mediaType}?language={language}&watch_region={region}&page={page}";
                if (extraQuery is null || !extraQuery.Contains("sort_by")) url += "&sort_by=popularity.desc";
                if (!string.IsNullOrEmpty(extraQuery)) url += "&" + extraQuery.TrimStart('&');
        if (providers.Length > 0) url += $"&with_watch_providers={Uri.EscapeDataString(providers)}";
        if (genreId is not null) url += $"&with_genres={genreId}";
        var r = await CachedAsync($"discover:{url}", ListTtl, c => GetAsync<TmdbPage<MediaSummary>>(url, c), ct);
        return r ?? TmdbPage<MediaSummary>.Empty;
    }

    public async Task<TmdbPage<MediaSummary>> GetListAsync(string path, string query = "", CancellationToken ct = default)
    {
        var url = path + (path.Contains('?') ? "&" : "?") + query.TrimStart('&');
        var r = await CachedAsync($"list:{url}", ListTtl, c => GetAsync<TmdbPage<MediaSummary>>(url, c), ct);
        return r ?? TmdbPage<MediaSummary>.Empty;
    }

    public async Task<IReadOnlyList<Genre>> GetGenresAsync(string mediaType, string language, CancellationToken ct = default)
    {
        if (mediaType is not ("movie" or "tv")) return [];
        var path = $"genre/{mediaType}/list?language={Uri.EscapeDataString(language)}";
        var response = await CachedAsync($"genres:{path}", ConfigTtl, token => GetAsync<GenreList>(path, token), ct);
        return (response?.Genres ?? []).Select(genre => SpanishGenre(genre, language)).ToArray();
    }

    // TMDb deja en inglés los géneros propios de las series («Action & Adventure», «Kids»…) aunque se pida en español.
    private static readonly Dictionary<int, string> SpanishTvGenres = new()
    {
        [10759] = "Acción y aventura", [10762] = "Infantil", [10763] = "Noticias", [10764] = "Telerrealidad",
        [10765] = "Ciencia ficción y fantasía", [10766] = "Telenovela", [10767] = "Entrevistas", [10768] = "Bélica y política",
    };

    internal static Genre SpanishGenre(Genre genre, string language) =>
        language.StartsWith("es", StringComparison.OrdinalIgnoreCase) && SpanishTvGenres.TryGetValue(genre.Id, out var name)
            ? new Genre { Id = genre.Id, Name = name } : genre;

    public async Task<IReadOnlyList<WatchProvider>> GetCatalogPlatformsAsync(string mediaType, string language,
        string region, CancellationToken ct = default)
    {
        if (mediaType is not ("movie" or "tv")) return [];
        var path = $"watch/providers/{mediaType}?language={Uri.EscapeDataString(language)}&watch_region={Uri.EscapeDataString(region)}";
        var response = await CachedAsync($"catalog-platforms:{path}", ConfigTtl, token => GetAsync<CatalogPlatforms>(path, token), ct);
        return response?.Results ?? [];
    }

    private sealed record GenreList(Genre[]? Genres);
    private sealed record CatalogPlatforms(WatchProvider[]? Results);

    private sealed record ExternalMovieResults(
        [property: System.Text.Json.Serialization.JsonPropertyName("movie_results")] MediaSummary[]? Movies);

    public async Task<MediaSummary?> FindMovieByImdbAsync(string id, string language, CancellationToken ct = default)
    {
        var path = $"find/{Uri.EscapeDataString(id)}?external_source=imdb_id&language={Uri.EscapeDataString(language)}";
        var result = await CachedAsync($"external:{path}", DetailTtl, token => GetAsync<ExternalMovieResults>(path, token), ct);
        return result?.Movies?.FirstOrDefault(movie => movie.Id > 0);
    }

    public Task<MediaDetail?> GetDetailAsync(string mediaType, int id, string language, CancellationToken ct = default) =>
        CachedAsync($"detail:{mediaType}:{id}:{language}", DetailTtl, async c =>
        {
            var detail = await GetAsync<MediaDetail>($"{mediaType}/{id}?language={language}&append_to_response=credits,{(mediaType == "movie" ? "release_dates" : "content_ratings,external_ids")}", c);
            if (detail is not null) detail.Genres = detail.Genres.Select(genre => SpanishGenre(genre, language)).ToList();
            return detail;
        }, ct);

    public Task<SeasonDetail?> GetSeasonAsync(int tvId, int season, string language, CancellationToken ct = default) =>
        CachedAsync($"season:{tvId}:{season}:{language}", DetailTtl,
            c => GetAsync<SeasonDetail>($"tv/{tvId}/season/{season}?language={language}", c), ct);

    public async Task<RegionProviders?> GetWatchProvidersAsync(string mediaType, int id, string region, CancellationToken ct = default)
    {
        var r = await CachedAsync($"providers:{mediaType}:{id}", DetailTtl,
            c => GetAsync<WatchProvidersResponse>($"{mediaType}/{id}/watch/providers", c), ct);
        return r is not null && r.Results.TryGetValue(region, out var rp) ? rp : null;
    }

    public async Task<TmdbPage<MediaSummary>> SearchMultiAsync(string query, string language, int page = 1, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return TmdbPage<MediaSummary>.Empty;
        var q = query.Trim();
        async Task<TmdbPage<MediaSummary>> Lookup(string term, int number) =>
            await CachedAsync($"search:{term.ToLowerInvariant()}:{language}:{number}", ListTtl,
                c => GetAsync<TmdbPage<MediaSummary>>($"search/multi?query={Uri.EscapeDataString(term)}&language={language}&page={number}", c), ct)
                ?? TmdbPage<MediaSummary>.Empty;

        var first = await Lookup(q, 1);
        // Si ningún resultado se parece a lo escrito sin espacios («southpark», «sout hpark»), se prueba partiendo la palabra en dos.
        var compact = Compact(q);
        if (first.Results.Count > 0 && HasTitleMatch(first, compact)) return page == 1 ? await PreferFamousAsync() : await Lookup(q, page);
        var splits = SplitVariants(q).ToArray();
        if (splits.Length > 0)
        {
            var attempts = await Task.WhenAll(splits.Select(term => Lookup(term, 1)));
            for (var i = 0; i < attempts.Length; i++)
                if (HasTitleMatch(attempts[i], compact)) return page == 1 ? attempts[i] : await Lookup(splits[i], page);
        }
        if (first.Results.Count > 0 && HasCloseMatch(first, compact)) return page == 1 ? await PreferFamousAsync() : await Lookup(q, page);
        // Letras contiguas cambiadas, primero cerca del final de las palabras largas.
        foreach (var candidate in SpellingVariants(q).Take(5))
        {
            ct.ThrowIfCancellationRequested();
            var corrected = await Lookup(candidate, 1);
            if (corrected.Results.Count > 0 && (first.Results.Count == 0 || HasCloseMatch(corrected, compact)))
                return page == 1 ? corrected : await Lookup(candidate, page);
        }
        // Una letra de más, de menos o equivocada («sout park», «south parl», «breking bad»): se busca sin cada palabra
        // (y cada palabra suelta) y se queda la lista con el título más parecido a lo escrito, ese primero.
        var partial = PartialVariants(q).ToArray();
        if (partial.Length > 0)
        {
            var found = await Task.WhenAll(partial.Select(term => Lookup(term, 1)));
            var best = found.SelectMany(result => result.Results.Select(item => (result, item, distance: Distance(item, compact))))
                .Where(candidate => candidate.distance <= Tolerance(compact.Length))
                .OrderBy(candidate => candidate.distance).ThenBy(candidate => Array.IndexOf(found, candidate.result))
                .FirstOrDefault();
            if (best.result is not null && page == 1)
            {
                // Los títulos parecidos de todas las consultas (con sus entregas: «South Park: …»), y después el resto de la mejor.
                var close = found.SelectMany(result => result.Results)
                    .Select(item => (item, distance: Distance(item, compact), related: Compact(item.DisplayTitle).StartsWith(Compact(best.item.DisplayTitle), StringComparison.Ordinal)))
                    .Where(candidate => candidate.distance <= Tolerance(compact.Length) || candidate.related)
                    .OrderBy(candidate => candidate.related && candidate.distance > Tolerance(compact.Length) ? 1 : 0).ThenBy(candidate => candidate.distance)
                    .Select(candidate => candidate.item);
                var results = close.Concat(best.result.Results).DistinctBy(item => (item.MediaType, item.Id)).ToList();
                return best.result with { Results = results, Correction = best.item.DisplayTitle };
            }
        }
        // Como en Netflix o Prime: si nada se parece, el título conocido (popular o en tendencia) más parecido a lo escrito.
        if (page == 1 && (await SuggestTitlesAsync(q, language, ct)).FirstOrDefault() is { } suggestion)
            return await WithSuggestionAsync(suggestion, first);
        return page == 1 ? first : await Lookup(q, page);

        // Lo que coincide es mucho menos conocido que un título famoso casi igual («simsons», «interstelar»): primero el famoso.
        async Task<TmdbPage<MediaSummary>> PreferFamousAsync()
        {
            var known = first.Results.Where(item => Distance(item, compact) <= Tolerance(compact.Length) ||
                Compact(item.DisplayTitle).Contains(compact, StringComparison.Ordinal)).Select(item => item.Popularity).DefaultIfEmpty(0).Max();
            return (await SuggestTitlesAsync(q, language, ct)).FirstOrDefault(item => Distance(item, compact) > 0 &&
                    item.Popularity > Math.Max(known * 10, 5) && !first.Results.Take(3).Any(result => result.Id == item.Id && result.MediaType == item.MediaType)) is { } famous
                ? await WithSuggestionAsync(famous, first) : first;
        }

        async Task<TmdbPage<MediaSummary>> WithSuggestionAsync(MediaSummary suggestion, TmdbPage<MediaSummary> typed)
        {
            var corrected = await Lookup(suggestion.DisplayTitle, 1);
            return corrected with
            {
                Results = [.. new[] { suggestion }.Concat(corrected.Results).Concat(typed.Results).DistinctBy(item => (item.MediaType, item.Id))],
                Correction = suggestion.DisplayTitle
            };
        }
    }

    /// <summary>Hasta tres títulos populares o en tendencia (películas y series) cuyo nombre se parece a lo escrito.</summary>
    public async Task<IReadOnlyList<MediaSummary>> SuggestTitlesAsync(string query, string language, CancellationToken ct = default)
    {
        var compact = Compact(query);
        if (compact.Length < 4) return [];
        var known = await KnownTitlesAsync(language, ct);
        return [.. known.Select(item => (item, distance: Distance(item, compact)))
            .Where(candidate => candidate.distance <= Tolerance(compact.Length))
            .OrderBy(candidate => candidate.distance).ThenByDescending(candidate => candidate.item.Popularity)
            .Select(candidate => candidate.item).DistinctBy(item => (item.MediaType, item.Id)).Take(3)];
    }

    private async Task<IReadOnlyList<MediaSummary>> KnownTitlesAsync(string language, CancellationToken ct)
    {
        var lang = "language=" + Uri.EscapeDataString(language);
        var lists = new List<(string Type, Task<TmdbPage<MediaSummary>> Page)>();
        foreach (var type in new[] { "movie", "tv" })
        {
            lists.Add((type, GetListAsync($"trending/{type}/week", lang, ct)));
            for (var number = 1; number <= 10; number++)
                lists.Add((type, GetListAsync($"{type}/popular", FormattableString.Invariant($"{lang}&page={number}"), ct)));
            // Los más votados: lo conocido aunque ahora no esté de moda.
            for (var number = 1; number <= 10; number++)
                lists.Add((type, GetListAsync($"discover/{type}", FormattableString.Invariant($"{lang}&sort_by=vote_count.desc&page={number}"), ct)));
        }
        var known = new List<MediaSummary>();
        foreach (var (type, pending) in lists)
        {
            try
            {
                foreach (var item in (await pending).Results)
                {
                    item.MediaType ??= type;
                    known.Add(item);
                }
            }
            catch (TmdbException) { }
        }
        return known;
    }

    private static int Tolerance(int length) => length switch { <= 4 => 0, <= 9 => 1, <= 15 => 2, _ => 3 };

    /// <summary>Distancia entre lo escrito y el título (o su comienzo, si el título es más largo), sin artículo inicial.</summary>
    internal static int Distance(MediaSummary item, string compact)
    {
        var best = int.MaxValue;
        foreach (var title in new[] { item.DisplayTitle, item.OriginalTitle ?? item.OriginalName })
        {
            var full = Compact(title);
            if (full.Length == 0) continue;
            foreach (var text in new[] { full, System.Text.RegularExpressions.Regex.Replace(full, "^(?:the|los|las|el|la)(?=.{3})", "") })
            {
                best = Math.Min(best, Edits(compact, text));
                if (text.Length > compact.Length + 1)
                    best = Math.Min(best, Math.Min(Edits(compact, text[..compact.Length]), Edits(compact, text[..(compact.Length + 1)])));
            }
        }
        return best;
    }

    /// <summary>Distancia de edición con intercambio de letras contiguas.</summary>
    internal static int Edits(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 4) return int.MaxValue / 2;
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }

    internal static bool HasCloseMatch(TmdbPage<MediaSummary> page, string compact) =>
        HasTitleMatch(page, compact) || page.Results.Any(item => Distance(item, compact) <= Tolerance(compact.Length));

    /// <summary>La búsqueda sin cada una de sus palabras y cada palabra larga suelta (hasta 8 consultas).</summary>
    internal static IEnumerable<string> PartialVariants(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is < 2 or > 6) yield break;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var terms = Enumerable.Range(0, words.Length).Select(skip => string.Join(' ', words.Where((_, i) => i != skip)))
            .Concat(words.OrderByDescending(word => word.Length));
        foreach (var term in terms.Where(term => Compact(term).Length >= 3).Take(8))
            if (seen.Add(term)) yield return term;
    }

    private static string Compact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var builder = new System.Text.StringBuilder();
        foreach (var c in text.Normalize(System.Text.NormalizationForm.FormD))
            if (char.IsLetterOrDigit(c)) builder.Append(char.ToLowerInvariant(c));
        return builder.ToString();
    }

    internal static bool HasTitleMatch(TmdbPage<MediaSummary> page, string compact) =>
        compact.Length > 0 && page.Results.Any(r => Compact(r.DisplayTitle).Contains(compact, StringComparison.Ordinal) ||
            Compact(r.OriginalTitle ?? r.OriginalName).Contains(compact, StringComparison.Ordinal));

    /// <summary>Partes de una palabra pegada o mal espaciada en dos (a partir de la mitad), p. ej. «southpark» → «south park».</summary>
    internal static IEnumerable<string> SplitVariants(string query)
    {
        if (query.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 2) yield break;
        var letters = new string(query.Where(char.IsLetter).Select(char.ToLowerInvariant).ToArray());
        if (letters.Length is < 6 or > 30) yield break;
        foreach (var cut in Enumerable.Range(3, letters.Length - 5).OrderBy(i => Math.Abs(i - letters.Length / 2.0)).Take(6))
            yield return letters[..cut] + " " + letters[cut..];
    }

    internal static IEnumerable<string> SpellingVariants(string query)
    {
        if (query.Length is < 4 or > 100) yield break;
        var words = System.Text.RegularExpressions.Regex.Matches(query, @"\p{L}{4,}")
            .OrderByDescending(word => word.Length).ToArray();
        for (var offset = 2; words.Length > 0 && offset <= words[0].Length; offset++)
        {
            foreach (var word in words.Where(w => w.Length >= offset))
            {
                var i = word.Index + word.Length - offset;
                if (query[i] == query[i + 1]) continue;
                var chars = query.ToCharArray();
                (chars[i], chars[i + 1]) = (chars[i + 1], chars[i]);
                yield return new string(chars);
            }
        }
    }

    public async Task<IReadOnlyList<Video>> GetVideosAsync(string mediaType, int id, string language, CancellationToken ct = default)
    {
        var r = await CachedAsync($"videos:{mediaType}:{id}:{language}", DetailTtl,
            c => GetAsync<VideosResponse>($"{mediaType}/{id}/videos?language={language}", c), ct);
        return r?.Results ?? [];
    }

    public Task<PersonDetail?> GetPersonAsync(int id, string language, CancellationToken ct = default) =>
        CachedAsync($"person:{id}:{language}", DetailTtl, token => GetAsync<PersonDetail>(
            $"person/{id}?language={Uri.EscapeDataString(language)}&append_to_response=combined_credits", token), ct);

    public Task<CollectionSummary?> GetCollectionAsync(int id, string language, CancellationToken ct = default) =>
        CachedAsync($"collection:{id}:{language}", DetailTtl, token => GetAsync<CollectionSummary>(
            $"collection/{id}?language={Uri.EscapeDataString(language)}", token), ct);

    public async Task<string?> GetTitleLogoAsync(string mediaType, int id, string language, CancellationToken ct = default)
    {
        if (mediaType is not ("movie" or "tv") || id <= 0) return null;
        var lang = language.Split('-')[0];
        if (lang.Length != 2 || !lang.All(char.IsAsciiLetter)) lang = "es";
        var result = await CachedAsync($"logos:{mediaType}:{id}:{lang}", DetailTtl, token =>
            GetAsync<TitleImages>($"{mediaType}/{id}/images?include_image_language={lang},en,null", token), ct);
        var logo = result?.Logos?.Where(image => !string.IsNullOrWhiteSpace(image.Path))
            .OrderBy(image => image.Language == lang ? 0 : image.Language == "en" ? 1 : 2)
            .ThenByDescending(image => image.VoteCount).FirstOrDefault();
        return logo is null ? null : await GetImageUrlAsync(logo.Path, "w500", ct);
    }

    public async Task<IReadOnlyList<string>> GetBackdropPathsAsync(string mediaType, int id, CancellationToken ct = default)
    {
        if (mediaType is not ("movie" or "tv") || id <= 0) return [];
        var result = await CachedAsync($"backdrops:{mediaType}:{id}", DetailTtl, token =>
            GetAsync<TitleImages>($"{mediaType}/{id}/images?include_image_language=null,es,en", token), ct);
        // Primero los fondos sin texto (fotogramas limpios), luego el resto.
        return [.. (result?.Backdrops ?? []).Where(image => !string.IsNullOrWhiteSpace(image.Path))
            .OrderBy(image => image.Language is null ? 0 : 1).ThenByDescending(image => image.VoteCount)
            .Select(image => image.Path!).Distinct().Take(40)];
    }

    private sealed record TitleImages(TitleLogo[]? Logos, TitleLogo[]? Backdrops = null);
    private sealed record TitleLogo(
        [property: System.Text.Json.Serialization.JsonPropertyName("file_path")] string? Path,
        [property: System.Text.Json.Serialization.JsonPropertyName("iso_639_1")] string? Language,
        [property: System.Text.Json.Serialization.JsonPropertyName("vote_count")] int VoteCount);

    // Títulos japoneses en alfabeto latino, primero los marcados como romaji.
    public async Task<IReadOnlyList<string>> GetAlternativeTitlesAsync(string mediaType, int id, CancellationToken ct = default)
    {
        if (mediaType is not ("movie" or "tv") || id <= 0) return [];
        var path = FormattableString.Invariant($"{mediaType}/{id}/alternative_titles");
        var response = await CachedAsync($"alternative:{path}", ConfigTtl, token => GetAsync<AlternativeTitleList>(path, token), ct);
        return [.. (response?.Results ?? response?.Titles ?? [])
            .Where(item => item.Country == "JP" && item.Title is { Length: > 0 } title && title.All(letter => letter < '\u0250'))
            .OrderByDescending(item => item.Type?.Contains("maji", StringComparison.OrdinalIgnoreCase) == true)
            .Select(item => item.Title!)];
    }

    private sealed record AlternativeTitleList(List<AlternativeTitle>? Results, List<AlternativeTitle>? Titles);
    private sealed record AlternativeTitle(string? Title, string? Type,
        [property: System.Text.Json.Serialization.JsonPropertyName("iso_3166_1")] string? Country);

    private async Task<T?> CachedAsync<T>(string key, TimeSpan ttl, Func<CancellationToken, Task<T?>> factory, CancellationToken ct) where T : class
    {
        if (cache.TryGetValue(key, out T? hit)) return hit;
        return await requests.RunAsync(key, async token =>
        {
            if (cache.TryGetValue(key, out T? current)) return current;
            var value = await factory(token);
            if (value is not null) cache.Set(key, value, ttl);
            return value;
        }, ct);
    }

    // TMDb (o su CDN) devuelve a ratos respuestas cortadas con un 200: el JSON acaba a medias. Se pide otra vez con un
    // parámetro que TMDb ignora, para que el CDN no repita la misma copia rota.
    private async Task<T?> GetAsync<T>(string url, CancellationToken ct) where T : class
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await GetOnceAsync<T>(attempt == 1 ? url : FormattableString.Invariant($"{url}{(url.Contains('?') ? '&' : '?')}reintento={Guid.NewGuid():N}"), ct); }
            catch (TmdbException ex) when (attempt < 4 && ex.InnerException is System.Text.Json.JsonException && !ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), ct);
            }
        }
    }

    private async Task<T?> GetOnceAsync<T>(string url, CancellationToken ct) where T : class
    {
        var policy = remote?.For("tmdb");
        if (policy is not null && !remote!.IsAvailable(policy, enabledByDefault: true, userEnabled: null))
            throw new TmdbException(string.IsNullOrWhiteSpace(policy.Message) ? "El catálogo de TMDB no está disponible en este momento." : policy.Message);
        using var limit = policy is null ? null : CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (policy is not null) limit!.CancelAfter(TimeSpan.FromSeconds(policy.TimeoutSeconds));
        var requestToken = limit?.Token ?? ct;
        try
        {
            Uri? destination = null;
            if (policy?.Endpoint is { } endpoint)
            {
                var approvedBase = new Uri(endpoint);
                if (Uri.TryCreate(url, UriKind.Absolute, out _) || !Uri.TryCreate(approvedBase, url, out destination) ||
                    !approvedBase.IsBaseOf(destination) || destination.UserInfo.Length != 0 || destination.Fragment.Length != 0)
                    throw new TmdbException("La ruta solicitada queda fuera del endpoint de TMDB permitido.");
            }
            using var response = destination is null
                ? await http.GetAsync(url, requestToken)
                : await http.GetAsync(destination, requestToken);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new TmdbException("TMDB rechaza el token (401). Usa el 'Token de acceso de lectura a la API' (el largo, eyJ...) en streamhub.settings.json y reinicia la app.");
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(requestToken);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex) when (limit?.IsCancellationRequested == true)
        {
            throw new TmdbException("TMDB superó el tiempo de respuesta configurado.", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            logger.LogWarning(ex, "Error al llamar a TMDB: {Url}", url);
            throw new TmdbException(ex is System.Text.Json.JsonException
                ? "TMDB está enviando respuestas incompletas. Prueba otra vez dentro de un momento."
                : "No se pudo obtener la información de TMDB: " + ex.Message, ex);
        }
    }
}
