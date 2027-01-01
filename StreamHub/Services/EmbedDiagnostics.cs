using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace StreamHub.Services;

public sealed class EmbedDiagnostics(IHttpClientFactory clients, ILogger<EmbedDiagnostics> logger)
{
    internal static readonly string[] Hosts = ["powvideo.org", "www.powvideo.org", "powwideo.org", "www.powwideo.org", "streamplay.to", "www.streamplay.to"];

    private static readonly string[] StreamtapeHosts = ["streamtape.com", "www.streamtape.com"];

    internal static IEnumerable<string> ProbeHosts => Hosts.Append("straemplay.org").Concat(StreamtapeHosts);

    internal static bool IsPowvideoEmbed(Uri url) =>
        HDFullDomainProvider.IsHttps(url) &&
        url.IdnHost is "powvideo.org" or "www.powvideo.org" or "powwideo.org" or "www.powwideo.org" &&
        Regex.IsMatch(url.AbsolutePath, @"\A/embed-[A-Za-z0-9_-]+\.html\z");

    internal static bool IsStreamtape(Uri url) => StreamtapeHosts.Contains(url.IdnHost);

    public Task<string> CheckAsync(Uri url, CancellationToken ct) => ProbeAsync(url, ct, followRedirect: true);

    internal static bool IsProbeUrl(Uri url) =>
        url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort &&
        url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 &&
        (IsStreamtape(url)
            ? Regex.IsMatch(url.AbsolutePath, @"\A/e/[A-Za-z0-9_-]+/?\z")
            : ProbeHosts.Contains(url.IdnHost) && Regex.IsMatch(url.AbsolutePath, @"\A/embed-[A-Za-z0-9_-]+\.html\z"));

    internal static bool HDFullRequiresSandbox(Uri url) =>
        !IsPowvideoEmbed(url) && (!IsProbeUrl(url) || !Hosts.Contains(url.IdnHost));

    private async Task<string> ProbeAsync(Uri url, CancellationToken ct, bool followRedirect)
    {
        if (!IsProbeUrl(url))
            return "La dirección de inserción queda fuera del diagnóstico del reproductor.";

        try
        {
            using var client = clients.CreateClient(url.IdnHost);
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            var status = (int)response.StatusCode;
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            var html = string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase);
            var headers = response.Headers;
            var challenge = headers.TryGetValues("cf-mitigated", out var mitigations) &&
                mitigations.Any(value => value.Equals("challenge", StringComparison.OrdinalIgnoreCase));
            var framePolicy = headers.TryGetValues("Content-Security-Policy", out var policies) &&
                policies.SelectMany(policy => policy.Split(';', ',')).Any(directive =>
                    directive.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                        .FirstOrDefault()?.Equals("frame-ancestors", StringComparison.OrdinalIgnoreCase) == true);
            var frameOptions = headers.TryGetValues("X-Frame-Options", out var frameValues)
                ? string.Join(", ", frameValues.SelectMany(value => value.Split(',')).Select(value =>
                    value.Trim().ToUpperInvariant() switch
                    {
                        "DENY" => "DENY",
                        "SAMEORIGIN" => "SAMEORIGIN",
                        _ => "valor no reconocido"
                    }).Distinct())
                : "ausente";
            var setsCookies = headers.Contains("Set-Cookie");
            var redirect = status is >= 300 and < 400 &&
                response.Headers.Location is { } location &&
                Uri.TryCreate(url, location, out var destination) &&
                destination.Scheme is "https" or "http" ? destination.IdnHost : null;
            logger.LogInformation(
                "Reproductor diagnóstico {Host} HTTP {Status} Destino={RedirectHost} HTML={Html} Cloudflare={Challenge} CSPFrameAncestors={FramePolicy} XFrameOptions={FrameOptions} SetCookie={SetsCookies}",
                url.IdnHost, status, redirect, html, challenge, framePolicy, frameOptions, setsCookies);

            var blocked = false;
            var body = "";
            if (html)
            {
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
                var prefix = new char[32768];
                body = new string(prefix, 0, await reader.ReadBlockAsync(prefix.AsMemory(), ct));
            }
            if (IsStreamtape(url) && html && !challenge)
            {
                blocked = body.AsSpan(0, Math.Min(body.Length, 16384)).Contains("Client blocked!", StringComparison.OrdinalIgnoreCase);
                logger.LogInformation("Streamtape diagnóstico: aviso de bloqueo={Blocked}", blocked);
            }
            // Qué es exactamente (verificación, límite, error del servidor o vídeo): solo se detecta, no se resuelve.
            var kind = PageBlock.Classify(status, name =>
                response.Headers.TryGetValues(name, out var values) ? string.Join(", ", values) : null, body);
            logger.LogInformation("Reproductor diagnóstico {Host}: {Kind}", url.IdnHost, PageBlock.Code(kind));

            var reason = blocked ? "Streamtape devolvió el aviso «Client blocked!»." : (challenge, status, html) switch
            {
                (true, _, _) => "Cloudflare devolvió un desafío de verificación.",
                (_, >= 300 and < 400, _) => redirect is null
                    ? "El proveedor devolvió una redirección sin destino HTTP válido."
                    : $"El servidor {url.IdnHost} pide al navegador que abra {redirect}.",
                (_, < 200 or >= 400, _) => "El proveedor devolvió un error HTTP.",
                (_, _, true) => "El proveedor devolvió HTML.",
                _ => "La respuesta tiene un tipo de contenido distinto del HTML esperado."
            };
            var summary = $"HTTP {status}. {reason} Detectado: {PageBlock.Label(kind)}." +
                $" X-Frame-Options: {frameOptions}. CSP frame-ancestors: {(framePolicy ? "presente" : "ausente")}." +
                (setsCookies ? " La respuesta intenta establecer cookies. Su aceptación se comprueba en el navegador." : "");
            if (followRedirect && !challenge && redirect is not null &&
                (url.IdnHost, redirect) is ("powvideo.org" or "www.powvideo.org", "powwideo.org")
                    or ("streamplay.to" or "www.streamplay.to", "straemplay.org"))
            {
                var target = new Uri(url, response.Headers.Location!);
                var result = await ProbeAsync(target, ct, followRedirect: false);
                return $"{summary} Comprobación de {redirect}: {result}";
            }

            return summary;
        }
        catch (HttpRequestException ex)
        {
            var reason = ex.InnerException switch
            {
                CuevanaHttpTransport.PublicOriginException => "DNS sin dirección pública autorizada",
                SocketException socket => socket.SocketErrorCode.ToString(),
                _ => ex.HttpRequestError.ToString()
            };
            logger.LogWarning("Reproductor diagnóstico {Host} sin respuesta HTTP. Motivo={Reason}", url.IdnHost, reason);
            return $"El proveedor no respondió por HTTP. Motivo: {reason}.";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Reproductor diagnóstico {Host} agotó el tiempo de espera", url.IdnHost);
            return "Se agotó el tiempo de espera al consultar el proveedor desde StreamHub.";
        }
    }
}
