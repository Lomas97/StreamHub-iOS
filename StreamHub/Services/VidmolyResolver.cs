using System.Text.RegularExpressions;

namespace StreamHub.Services;

/// <summary>
/// Vidmoly (servidor de HDFull): su página publica el HLS en claro (<c>sources: [{ file: '…master.m3u8…' }]</c>), y ese .m3u8
/// acepta cualquier navegador, sin Referer y con CORS abierto. Sale como vídeo directo («Vidmoly directo») para no abrir su
/// página, que en Windows bloquea SmartScreen (vidmoly.biz) y que además carga publicidad. Va atado a la red de quien lo
/// pide: en casa el servidor y el visor comparten conexión.
/// </summary>
internal sealed partial class VidmolyResolver(HttpClient http)
{
    internal const string Host = "vidmoly.biz";
    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    internal static bool Handles(Uri? url) => url is { Scheme: "https", IsDefaultPort: true, Query.Length: 0 } &&
        url.IdnHost is "vidmoly.biz" or "vidmoly.to" && EmbedPath().IsMatch(url.AbsolutePath);

    public async Task<Uri?> ResolveAsync(Uri embed, CancellationToken ct)
    {
        if (!Handles(embed)) return null;
        try
        {
            // Siempre en vidmoly.biz (el cliente está atado a ese host), sin el tamaño del marco.
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{Host}/embed-{EmbedPath().Match(embed.AbsolutePath).Groups["id"].Value}.html");
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.Accept.ParseAdd("text/html");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return null;
            await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, ct);
            return Extract(await response.Content.ReadAsStringAsync(ct));
        }
        catch (HttpRequestException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (RegexMatchTimeoutException) { return null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    /// <summary>El primer .m3u8 HTTPS público de <c>sources</c> del reproductor.</summary>
    internal static Uri? Extract(string html)
    {
        foreach (Match file in SourceFile().Matches(html))
        {
            if (Uri.TryCreate(file.Groups["url"].Value, UriKind.Absolute, out var url) &&
                url is { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, HostNameType: UriHostNameType.Dns } &&
                url.IdnHost.Contains('.') && url.AbsolutePath.EndsWith(".m3u8", StringComparison.Ordinal))
                return url;
        }
        return null;
    }

    [GeneratedRegex(@"^/embed-(?<id>[a-z0-9]{8,16})(?:-\d{2,4}x\d{2,4})?\.html$")]
    private static partial Regex EmbedPath();
    [GeneratedRegex(@"sources\s*:\s*\[\s*\{\s*file\s*:\s*['""](?<url>https://[^'""\s]{1,2048})['""]", RegexOptions.None, matchTimeoutMilliseconds: 2000)]
    private static partial Regex SourceFile();
}
