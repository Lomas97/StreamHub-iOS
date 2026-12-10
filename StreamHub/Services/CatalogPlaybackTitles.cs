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
