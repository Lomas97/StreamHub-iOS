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
        if (query.TmdbId is not > 0 || spanish is not null && english is not null)
            return query with { SpanishTitle = spanish, EnglishTitle = english };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var localized = await Task.WhenAll(ReadTitleAsync(spanish, "es-ES"), ReadTitleAsync(english, "en-US"));
        return query with { SpanishTitle = localized[0], EnglishTitle = localized[1] };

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
