using System.Text.RegularExpressions;
using StreamHub.Models;

namespace StreamHub.Services;

internal sealed record HDFullPlaybackDiagnostic(string Message, string Report)
{
    private static readonly Regex ScriptBody = new(
        @"<script\b[^>]*>(?<body>.*?)</script\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex EmbedReference = new(
        @"(?:embed[-/]|<iframe\b)", RegexOptions.IgnoreCase);
    private static readonly Regex DirectReference = new(
        @"\.(?:mp4|webm|m3u8|ogv)(?=[?&#'""\s<]|$)", RegexOptions.IgnoreCase);
    private static readonly Regex RequestMarker = new(
        @"\bfetch\s*\(|\bXMLHttpRequest\b|\.ajax\s*\(", RegexOptions.IgnoreCase);

    internal static HDFullPlaybackDiagnostic Create(string html, int status, string? mediaType,
        string host, bool authenticated, HDFullVersionData data, string registry,
        IReadOnlyList<HDFullVersion> versions)
    {
        var elements = HDFullHtml.Elements(html).Where(element => !element.Closing).ToArray();
        var embedList = elements.Any(element => element.Attributes.GetValueOrDefault("id") == "embed-list");
        var frames = elements.Where(element => element.Name == "iframe").ToArray();
        var iframeUrls = frames.Count(element => Has(element.Attributes, "src", "data-src"));
        var embedAttributes = elements.Count(element => Has(element.Attributes, "data-embed", "data-embed-url"));
        var providerAttributes = elements.Count(element => Has(element.Attributes, "data-provider"));
        var codeAttributes = elements.Count(element => Has(element.Attributes, "data-code", "data-video-id", "data-link-id"));
        var videos = elements.Count(element => element.Name is "video" or "source" && Has(element.Attributes, "src"));
        var links = elements.Where(element => element.Name == "a")
            .Select(element => element.Attributes.GetValueOrDefault("href") ?? "").ToArray();
        var embedLinks = links.Count(value => EmbedReference.IsMatch(value));
        var directLinks = links.Count(value => DirectReference.IsMatch(value));
        var scripts = ScriptBody.Matches(html);
        var scriptEmbeds = scripts.Count(script => EmbedReference.IsMatch(script.Groups["body"].Value));
        var scriptMedia = scripts.Count(script => DirectReference.IsMatch(script.Groups["body"].Value));
        var scriptRequests = scripts.Count(script => RequestMarker.IsMatch(script.Groups["body"].Value));
        var csrfPresent = !string.IsNullOrWhiteSpace(HDFullHtml.Csrf(HDFullHtml.VisibleMarkup(html)));
        var direct = versions.Count(version => version.Kind == HDFullVersionKind.Direct);
        var embeds = versions.Count(version => version.Kind == HDFullVersionKind.Embed);
        var unavailable = versions.Count - direct - embeds;

        var category = "enlace no encontrado";
        var message = "La ficha recibida no muestra ningún enlace ni identificador de reproducción reconocible.";
        if (direct + embeds > 0)
        {
            category = "enlace utilizable";
            message = "La ficha contiene al menos un enlace de reproducción utilizable.";
        }
        else if (status == 206 || string.IsNullOrWhiteSpace(html))
        {
            category = "respuesta incompleta";
            message = "HDFull devolvió un cuerpo vacío o indicó que la respuesta era parcial.";
        }
        else if (data.InlineAdLength > 0 && !data.InlineAdDecoded && data.RowCount == 0)
        {
            category = "datos codificados presentes";
            message = "La ficha contiene datos en var ad, pero StreamHub aún no puede interpretarlos como versiones.";
        }
        else if (data.NeedsTemplates || data.RowsWithoutAddress > 0 || unavailable > 0 && versions.All(v => v.Url is null))
        {
            category = "versiones sin enlace utilizable";
            message = "Se identificaron versiones, pero sus enlaces faltan, no se pudieron resolver o no están autorizados.";
        }
        else if (data.MalformedJson > 0 || data.ProviderScript || data.ViewScript || codeAttributes > 0 ||
                 embedAttributes + iframeUrls + embedLinks + directLinks + videos + scriptEmbeds + scriptMedia > 0 ||
                 data.JsonScripts > 0 || mediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
        {
            category = "formato no reconocido";
            message = "La ficha contiene señales de reproductores o datos estructurados que StreamHub no pudo interpretar.";
        }

        // El informe contiene exclusivamente indicadores, recuentos y el host validado.
        var reportedType = mediaType?.ToLowerInvariant() switch
        {
            "text/html" => "text/html",
            "application/xhtml+xml" => "application/xhtml+xml",
            "application/json" => "application/json",
            "text/plain" => "text/plain",
            null => "sin declarar",
            _ => "otro"
        };

        return new(message, $"""
            HDFull DIAGNÓSTICO DE REPRODUCCIÓN
            Resultado: {category}
            Ficha: host={host}; HTTP={status}; tipo={reportedType}; caracteres={html.Length}; sesión autenticada={authenticated}; campo CSRF presente={csrfPresent}
            HTML: embed-list presente={embedList}; iframe={frames.Length}; iframe con origen={iframeUrls}; video/source con origen={videos}; enlaces con aspecto de inserción={embedLinks}; enlaces con extensión multimedia={directLinks}
            Atributos: inserción={embedAttributes}; proveedor={providerAttributes}; identificadores de versión={codeAttributes}
            Scripts: total={scripts.Count}; en línea={data.InlineScripts}; con referencias a inserción={scriptEmbeds}; con referencias a medios={scriptMedia}; con indicios de peticiones dinámicas={scriptRequests}
            Datos: var ad caracteres={data.InlineAdLength}; var ad decodificado={data.InlineAdDecoded}; scripts JSON={data.JsonScripts}; JSON no interpretable={data.MalformedJson}; versiones={data.RowCount}; con URL={data.RowsWithUrl}; con código={data.RowsWithCode}; sin URL ni código={data.RowsWithoutAddress}
            Catálogo: providers.js referenciado={data.ProviderScript}; script de vista referenciado={data.ViewScript}; watch.js referenciado={data.WatchScript}; consulta={registry}; plantillas reconocidas={data.TemplateCount}
            Parser: directos={direct}; iframes autorizados={embeds}; versiones no utilizables={unavailable}
            FIN HDFull DIAGNÓSTICO
            """);
    }

    private static bool Has(IReadOnlyDictionary<string, string> attributes, params string[] names) =>
        names.Any(name => !string.IsNullOrWhiteSpace(attributes.GetValueOrDefault(name)));
}
