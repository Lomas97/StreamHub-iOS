using System.Text.Json;
using StreamHub.Models;

namespace StreamHub.Services;

internal static class HDFullSearchResponse
{
    // Solo se registran nombres de campos conocidos y tipos. Las claves desconocidas
    // pueden contener títulos, identificadores o datos de cuenta.
    private static readonly HashSet<string> DiagnosticFields = new(StringComparer.Ordinal)
    {
        "status", "success", "error", "message", "data", "results", "items", "movies",
        "shows", "total", "count", "html", "title", "name", "url", "href", "year", "permalink"
    };

    internal static IReadOnlyList<HDFullMatch> Parse(
        string body, Uri page, string? mediaType, int status, ILogger logger)
    {
        var trimmed = body.AsSpan().TrimStart();
        var declaredJson = mediaType?.EndsWith("/json", StringComparison.OrdinalIgnoreCase) == true ||
            mediaType?.EndsWith("+json", StringComparison.OrdinalIgnoreCase) == true;
        if (declaredJson || !trimmed.IsEmpty && trimmed[0] is '{' or '[')
        {
            var shape = "JSON inválido";
            try
            {
                using var json = JsonDocument.Parse(body);
                shape = DescribeJson(json.RootElement, 0);
            }
            catch (JsonException)
            {
                // El mensaje de la excepción puede incluir contenido de la respuesta.
            }

            logger.LogWarning("HDFull buscar: URL final {Url}, HTTP {Status}, Content-Type {Type}, estructura {Shape}, caracteres {Length}",
                page.GetLeftPart(UriPartial.Path), status, mediaType, shape, body.Length);
            throw new HDFullException(HDFullFailure.Parse,
                "HDFull respondió a la búsqueda con un formato JSON todavía sin verificar. Consulta el diagnóstico «HDFull buscar».");
        }

        var markup = HDFullHtml.VisibleMarkup(body);
        var links = HDFullHtml.Tags(markup, "a").ToArray();
        var catalogueLinks = links.Count(tag =>
            HDFullHtml.TryCatalogueLink(page, tag.GetValueOrDefault("href"), out _, out _));
        var forms = HDFullHtml.Tags(markup, "form").ToArray();
        var inputs = HDFullHtml.Tags(markup, "input").Select(tag => tag.GetValueOrDefault("name")).ToHashSet();
        var scripts = HDFullHtml.Tags(body, "script").ToArray();
        var format = string.IsNullOrWhiteSpace(body) ? "cuerpo vacío"
            : HDFullHtml.Tags(markup, "html").Any() ? "documento HTML"
            : trimmed.StartsWith("<", StringComparison.Ordinal) ? "fragmento HTML" : "texto u otro";
        // Una redirección a portada puede mostrar recomendaciones ajenas a la búsqueda.
        var results = page.AbsolutePath == "/" ? null : HDFullHtml.ParseSearch(markup, page);
        logger.LogInformation(
            "HDFull buscar: URL final {Url}, HTTP {Status}, Content-Type {Type}, formato {Format}, caracteres {Length}, enlaces {Links}, a fichas {CatalogueLinks}, formularios {Forms}, campo query={Query}, campos de acceso={LoginFields}, scripts {Scripts}, scripts JSON {JsonScripts}, fichas interpretadas {Matches}",
            page.GetLeftPart(UriPartial.Path), status, mediaType, format, body.Length, links.Length, catalogueLinks,
            forms.Length, inputs.Contains("query"), inputs.Contains("username") && inputs.Contains("password"),
            scripts.Length, scripts.Count(tag => tag.GetValueOrDefault("type") == "application/json"), results?.Count);

        return results ?? throw new HDFullException(HDFullFailure.Parse,
            "HDFull devolvió una respuesta de búsqueda sin fichas reconocibles ni una indicación de cero resultados. Consulta el diagnóstico «HDFull buscar».");
    }

    private static string DescribeJson(JsonElement element, int depth) => element.ValueKind switch
    {
        JsonValueKind.Array when element.GetArrayLength() > 0 && depth < 2 =>
            $"array[{element.GetArrayLength()}] de {DescribeJson(element[0], depth + 1)}",
        JsonValueKind.Array => $"array[{element.GetArrayLength()}]",
        JsonValueKind.Object when depth < 2 => DescribeObject(element, depth),
        _ => element.ValueKind.ToString()
    };

    private static string DescribeObject(JsonElement element, int depth)
    {
        var fields = element.EnumerateObject().ToArray();
        var known = fields.Where(field => DiagnosticFields.Contains(field.Name)).DistinctBy(field => field.Name)
            .Select(field => $"{field.Name}: {DescribeJson(field.Value, depth + 1)}");
        return $"objeto[{fields.Length}] {{{string.Join(", ", known)}}}";
    }
}
