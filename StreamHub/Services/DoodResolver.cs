using System.Net;
using System.Text.RegularExpressions;

namespace StreamHub.Services;

/// <summary>
/// DoodStream: su reproductor pide a /pass_md5/… la base del MP4 y le añade unos caracteres, el token y la hora
/// (lo mismo que hace el resolvedor de Kodi). Así la opción sale también como vídeo directo, que el televisor
/// reproduce sin abrir la página del servidor ni su publicidad. El MP4 acepta cualquier navegador y origen.
/// Dood cambia de dominio a menudo (doodstream.com → my3cloud.com…): se siguen hasta tres redirecciones HTTPS
/// a direcciones públicas, siempre con la misma ruta /e/código.
/// </summary>
internal sealed partial class DoodResolver(HttpClient http)
{
    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    internal static bool Handles(Uri? url) => url is { Scheme: "https", IsDefaultPort: true, Query.Length: 0 } &&
        EmbedPath().IsMatch(url.AbsolutePath);

    /// <summary>Solo HTTPS al 443 y a direcciones públicas, sin cookies ni proxy; las redirecciones se revisan a mano.</summary>
    internal static HttpMessageHandler CreateHandler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectCallback = (context, ct) => CuevanaHttpTransport.ConnectAsync(context.DnsEndPoint.Host, context, false, ct)
    };

    public async Task<Uri?> ResolveAsync(Uri embed, CancellationToken ct)
    {
        if (!Handles(embed)) return null;
        try
        {
            var page = embed;
            string? html = null;
            for (var hop = 0; hop < 4 && html is null; hop++)
            {
                using var request = Request(page, referrer: null);
                request.Headers.Accept.ParseAdd("text/html");
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if ((int)response.StatusCode is >= 300 and < 400)
                {
                    if (response.Headers.Location is not { } location || !Uri.TryCreate(page, location, out var next) ||
                        !Handles(next) || EmbedCode(next) != EmbedCode(embed)) return null;
                    page = next;
                    continue;
                }
                if (!response.IsSuccessStatusCode) return null;
                await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, ct);
                html = await response.Content.ReadAsStringAsync(ct);
            }
            if (html is null || PassPath().Match(html) is not { Success: true } pass) return null;

            using var baseRequest = Request(new Uri(page, pass.Value), page);
            using var baseResponse = await http.SendAsync(baseRequest, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!baseResponse.IsSuccessStatusCode) return null;
            await baseResponse.Content.LoadIntoBufferAsync(4096, ct);
            return Build((await baseResponse.Content.ReadAsStringAsync(ct)).Trim(), pass.Groups["token"].Value,
                DateTimeOffset.UtcNow, Random.Shared);
        }
        catch (HttpRequestException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (RegexMatchTimeoutException) { return null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    /// <summary>Base que devuelve /pass_md5 + 10 caracteres + token y hora, solo si la base es HTTPS pública y sin consulta.</summary>
    internal static Uri? Build(string address, string token, DateTimeOffset now, Random random)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || url is not { Scheme: "https", IsDefaultPort: true } ||
            url.Query.Length > 0 || url.Fragment.Length > 0 || url.UserInfo.Length > 0 || IPAddress.TryParse(url.IdnHost, out _) ||
            !url.IdnHost.Contains('.') || !TokenText().IsMatch(token))
            return null;
        var noise = string.Create(10, random, (span, r) => { for (var i = 0; i < span.Length; i++) span[i] = Alphabet[r.Next(Alphabet.Length)]; });
        return new Uri($"{url.AbsoluteUri}{noise}?token={token}&expiry={now.ToUnixTimeMilliseconds()}");
    }

    private static HttpRequestMessage Request(Uri url, Uri? referrer)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        if (referrer is not null) request.Headers.Referrer = referrer;
        return request;
    }

    private static string EmbedCode(Uri url) => url.AbsolutePath[(url.AbsolutePath.LastIndexOf('/') + 1)..];

    [GeneratedRegex(@"^/[ed]/[a-z0-9]{8,16}$")]
    private static partial Regex EmbedPath();
    [GeneratedRegex(@"/pass_md5/[A-Za-z0-9-]{1,200}/(?<token>[A-Za-z0-9]{8,64})(?=['""])", RegexOptions.None, matchTimeoutMilliseconds: 2000)]
    private static partial Regex PassPath();
    [GeneratedRegex(@"^[A-Za-z0-9]{8,64}$")]
    private static partial Regex TokenText();
}
