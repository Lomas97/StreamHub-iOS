using StreamHub.Models;

namespace StreamHub.Services;

internal static class CatalogTrailer
{
    internal static async Task<IResult> GetAsync(string type, int id, string? language, ITmdbClient tmdb, CancellationToken ct)
    {
        if (type is not ("movie" or "tv") || id <= 0) return Results.BadRequest();
        try
        {
            var key = await FindKeyAsync(type, id, language, tmdb, ct);
            return key is null ? Results.NoContent() : Results.Ok(new { key });
        }
        catch (TmdbException) { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
    }

    internal static async Task<string?> FindKeyAsync(string type, int id, string? language, ITmdbClient tmdb, CancellationToken ct)
    {
        var locale = language is { Length: 5 } && language[2] == '-' &&
            language.All(c => char.IsAsciiLetter(c) || c == '-') ? language : "es-ES";
        var key = Select(await tmdb.GetVideosAsync(type, id, locale, ct));
        return key is null && !locale.Equals("en-US", StringComparison.OrdinalIgnoreCase)
            ? Select(await tmdb.GetVideosAsync(type, id, "en-US", ct))
            : key;
    }

    internal static string? Select(IEnumerable<Video> items) =>
        items.Where(item => item.Site == "YouTube" && item.Type is "Trailer" or "Teaser" &&
                item.Key is { Length: 11 } key && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            .OrderBy(item => item.Type == "Trailer" ? 0 : 1).Select(item => item.Key).FirstOrDefault();
}
