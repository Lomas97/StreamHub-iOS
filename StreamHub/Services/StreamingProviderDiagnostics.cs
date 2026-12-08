using System.Collections.Concurrent;

namespace StreamHub.Services;

public sealed record StreamingAvailability(DateTimeOffset CheckedAt, string Result);

public sealed class StreamingProviderDiagnostics(ILogger<StreamingProviderDiagnostics> logger)
{
    private readonly ConcurrentDictionary<string, StreamingAvailability> results = new();

    public StreamingAvailability? Latest(string id) => results.GetValueOrDefault(id);

    internal async Task<string> CheckVivariumFrameAsync(Uri page, CancellationToken ct)
    {
        if (VivariumProbe.ParseEpisodePage(page.AbsoluteUri) is null)
            return "La dirección no es una ficha de episodio admitida para esta prueba.";

        try
        {
            using var client = new HttpClient(CuevanaHttpTransport.CreateFor(page.IdnHost)) { Timeout = TimeSpan.FromSeconds(7) };
            using var response = await client.GetAsync(page, HttpCompletionOption.ResponseHeadersRead, ct);
            var xfo = response.Headers.TryGetValues("X-Frame-Options", out var values)
                ? string.Join(", ", values.Select(value => value.Trim().ToUpperInvariant() switch
                {
                    "DENY" => "DENY",
                    "SAMEORIGIN" => "SAMEORIGIN",
                    _ => "valor no reconocido"
                }).Distinct())
                : "ausente";
            var csp = response.Headers.TryGetValues("Content-Security-Policy", out var policies) &&
                policies.SelectMany(policy => policy.Split(';', ',')).Any(directive =>
                    IsFrameAncestors(directive));
            var challenge = response.Headers.TryGetValues("cf-mitigated", out var flags) &&
                flags.Contains("challenge", StringComparer.OrdinalIgnoreCase);
            var status = (int)response.StatusCode;
            var redirect = status is >= 300 and < 400 && response.Headers.Location is { } location &&
                Uri.TryCreate(page, location, out var destination) ? $" Redirección a {destination.IdnHost}." : "";
            var summary = $"HTTP {status}. X-Frame-Options: {xfo}. CSP frame-ancestors: {(csp ? "presente" : "ausente")}." +
                (challenge ? " Cloudflare exige verificación." : "") + redirect;
            logger.LogInformation("Vivarium diagnóstico {Host}: {Result}", page.IdnHost, summary);
            return summary;
        }
        catch (HttpRequestException ex)
        {
            var reason = ex.InnerException is CuevanaHttpTransport.PublicOriginException
                ? "DNS sin IP pública autorizada" : ex.HttpRequestError.ToString();
            logger.LogWarning("Vivarium diagnóstico {Host}: sin respuesta HTTP ({Reason})", page.IdnHost, reason);
            return $"StreamHub no recibió respuesta HTTP ({reason}). El navegador puede dar un resultado distinto.";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return "Vivarium agotó el tiempo de espera desde el servidor de StreamHub.";
        }
    }

    private static bool IsFrameAncestors(string directive) =>
        directive.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Equals("frame-ancestors", StringComparison.OrdinalIgnoreCase) == true;

    public async Task CheckAsync(string id, Uri endpoint, CancellationToken ct)
    {
        if (endpoint.Scheme != Uri.UriSchemeHttps || !endpoint.IsDefaultPort || endpoint.UserInfo.Length != 0 ||
            endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 || endpoint.HostNameType != UriHostNameType.Dns) return;
        var host = endpoint.IdnHost;

        string result;
        try
        {
            using var client = new HttpClient(CuevanaHttpTransport.CreateFor(host)) { Timeout = TimeSpan.FromSeconds(5) };
            using var request = new HttpRequestMessage(HttpMethod.Head, endpoint);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var target = response.Headers.Location;
            result = $"HTTP {(int)response.StatusCode}";
            if ((int)response.StatusCode is >= 300 and < 400 && target?.IsAbsoluteUri == true)
                result += $" → {target.IdnHost}";
            if (response.Headers.TryGetValues("cf-mitigated", out var values) && values.Contains("challenge"))
                result += " · desafío de Cloudflare";
        }
        catch (HttpRequestException ex)
        {
            result = ex.InnerException is CuevanaHttpTransport.PublicOriginException
                ? "DNS sin dirección pública autorizada" : $"Sin respuesta HTTP ({ex.HttpRequestError})";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            result = "Tiempo de espera agotado";
        }

        results[id] = new(DateTimeOffset.UtcNow, $"{host} · {result}");
        logger.LogInformation("Disponibilidad {Provider} en {Host}: {Result}", id, host, result);
    }
}
