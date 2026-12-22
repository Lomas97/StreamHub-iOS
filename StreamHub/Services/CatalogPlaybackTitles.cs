namespace StreamHub.Services;

internal static class CatalogPlaybackTitles
{
    internal static async Task<SourceQuery> ResolveAsync(ITmdbClient tmdb, SourceQuery query, CancellationToken ct,
        ILogger? logger = null)
    {
        var originalLanguage = query.OriginalLanguage?.Split('-', 2)[0];
        var catalogLanguage = query.CatalogLanguage?.Split('-', 2)[0];
        var spanish = query.SpanishTitle ?? (catalogLanguage == "es" ? query.Title : originalLanguage == "es" ? query.OriginalTitle : null);
        var english = query.EnglishTitle ?? (catalogLanguage == "en" ? query.Title : originalLanguage == "en" ? query.OriginalTitle : null);
        if (query.TmdbId is not > 0)
            return query with { SpanishTitle = spanish, EnglishTitle = english };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var localized = await Task.WhenAll(ReadTitleAsync(spanish, "es-ES"), ReadTitleAsync(english, "en-US"),
            ReadTitleAsync(query.LatinTitle, "es-MX"));
        return query with { SpanishTitle = localized[0], EnglishTitle = localized[1], LatinTitle = localized[2] };

        async Task<string?> ReadTitleAsync(string? title, string language)
        {
            if (!string.IsNullOrWhiteSpace(title)) return title;
            try { return (await tmdb.GetDetailAsync(query.MediaType, query.TmdbId.Value, language, timeout.Token))?.DisplayTitle; }
            catch (Exception ex) when (ex is TmdbException or HttpRequestException ||
                ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                logger?.LogDebug("No se pudo obtener el título de {Type} {Id} en {Language}: {Error}.",
                    query.MediaType, query.TmdbId, language, ex.GetType().Name);
                return null;
            }
        }
    }
}

internal sealed record FilmTimeline(string Name, int[] Movies)
{
    // Orden narrativo de la selección. Los títulos y las carátulas proceden del catálogo del perfil.
    internal static readonly FilmTimeline[] All =
    [
        new("Star Wars", [1893, 1894, 1895, 348350, 330459, 11, 1891, 1892, 140607, 181808, 181812]),
        new("La Tierra Media", [49051, 57158, 122917, 120, 121, 122]),
        new("El universo de Expediente Warren", [439079, 396422, 968051, 250546, 138843, 521029, 480414, 259693, 423108, 1038392]),
        new("Marvel · Saga del Infinito", [1771, 299537, 1726, 10138, 1724, 10195, 24428, 68721, 76338, 100402, 118340, 283995, 99861, 102899, 271110, 284054, 315635, 284052, 284053, 363088, 299536, 299534, 429617]),
    ];

    internal async Task<List<StreamHub.Models.MediaSummary>> ReadAsync(ITmdbClient tmdb, string language, CancellationToken ct)
    {
        var items = new List<StreamHub.Models.MediaSummary>();
        foreach (var group in Movies.Chunk(5))
        {
            var results = await Task.WhenAll(group.Select(async id =>
            {
                try { return await tmdb.GetDetailAsync("movie", id, language, ct); }
                catch (TmdbException) { return null; }
            }));
            foreach (var movie in results)
                if (movie is { Adult: false }) items.Add(movie);
        }
        return items;
    }
}

internal static class SagaIndex
{
    internal static readonly int[] Featured = [1241, 10, 119, 328, 9485, 313086, 86311, 8091, 84, 2344, 404609, 726871,
        121938, 263, 87096, 645, 295, 10194, 87359, 131635, 748, 528, 8650, 8945, 531241, 33514, 131292, 1570];
    internal sealed record Entry(int Id, string Name);
    private static readonly SemaphoreSlim Gate = new(1,1);
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 8000000 };
    private static DateTime refresh;
    private static Entry[] cache = [];

    public static async Task<Entry[]> ReadAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            if (DateTime.UtcNow < refresh) return cache;
            for (int age = 1; age <= 3; age++)
            {
                try
                {
                    var date = DateTime.UtcNow.AddDays(-age).ToString("MM_dd_yyyy", System.Globalization.CultureInfo.InvariantCulture);
                    var bytes = await Client.GetByteArrayAsync($"https://files.tmdb.org/p/exports/collection_ids_{date}.json.gz", ct);
                    using var raw = new MemoryStream(bytes);
                    using var zip = new System.IO.Compression.GZipStream(raw, System.IO.Compression.CompressionMode.Decompress);
                    using var reader = new StreamReader(bytes is [31, 139, ..] ? (Stream)zip : raw);
                    var entries = new List<Entry>();
                    while (await reader.ReadLineAsync(ct) is { } line && entries.Count < 100000)
                    {
                        using var json = System.Text.Json.JsonDocument.Parse(line);
                        var value = json.RootElement;
                        if (value.TryGetProperty("id", out var id) && id.TryGetInt32(out var number) && number > 0 &&
                            value.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } text)
                            entries.Add(new(number, text));
                    }
                    if (entries.Count == 0) continue;
                    cache = entries.DistinctBy(e => e.Id).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToArray();
                    refresh = DateTime.UtcNow.AddHours(24);
                    return cache;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or
                    IOException or System.Text.Json.JsonException or OperationCanceledException or InvalidDataException)
                { /* Probar la exportación anterior si la diaria no está disponible. */ }
            }
            refresh = DateTime.UtcNow.AddMinutes(5);
            return cache;
        }
        finally { Gate.Release(); }
    }
}
