using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreamHub.Services;

internal sealed record VivariumMovieResult(string Message, IReadOnlyList<VivariumMovieStream> Streams);
internal sealed record VivariumMovieStream(string Provider, string Quality, Uri Url, StreamType Format, string? Audio);

internal sealed class VivariumMovieSource(HttpClient client) : IMediaSourceProvider
{
    internal const string ProviderId = "vivarium-direct";
    public string Id => ProviderId;
    public string Name => "Vivarium (directo)";
    public bool Supports(string mediaType) => mediaType == "movie";
    public Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SourceMatch>>(query is { MediaType: "movie", TmdbId: 1058424 }
            ? [new(query.Title, query.Year, HopePage.AbsoluteUri, [])] : []);

    public async Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        if (match.Locator != HopePage.AbsoluteUri || episode is not null) return new(null, []);
        var result = await ResolveHopeAsync(ct);
        return new(HopePage, result.Streams.Select(s => new PlaybackSource(s.Url, PlaybackMode.Direct, s.Provider,
            s.Audio, null, s.Quality, SourceId: Id, Format: s.Format)).ToList(), result.Message);
    }
    internal static readonly Uri HopePage = new("https://vivarium.st/m/hope-1058424?w=1");
    internal const string HopeRequest = "https://vivarium.st/api/es?id=1058424&type=movie&dubs=1";
    // El navegador añade al=en. Dejarlo fuera de la petición por defecto para comparar en los logs.
    internal const string ObservedBrowserAudioLanguage = "en";

    private static readonly Regex DiagnosticSecrets = new(
        """(?:[a-z][a-z0-9+.-]*:)?//[^\s<>"']+|\b(?:set-cookie|cookie|authorization)\b["']?\s*[:=]\s*(?:"[^"]*"|'[^']*'|[^\r\n}]+)|\b(?:t|token|sig|signature)\b["']?\s*[:=]\s*(?:"[^"]*"|'[^']*'|[^\s"'&,;<>}\]]+)|[A-Za-z0-9_/+%-]{24,}=*""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal async Task<VivariumMovieResult> ResolveHopeAsync(CancellationToken ct)
    {
        var page = await ReadPageAsync(ct);
        if (page.Streams.Count > 0 || page.Stop) return new(page.Message, page.Streams);

        var events = await ReadEventsAsync(ct);
        return events with { Message = $"{page.Message} /api/es: {events.Message}" };
    }

    private async Task<(string Message, List<VivariumMovieStream> Streams, bool Stop)> ReadPageAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(7));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, HopePage);
            request.Headers.Accept.ParseAdd("text/html");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var status = $"Ficha de Hope: HTTP {(int)response.StatusCode}.";
            if (!response.IsSuccessStatusCode || response.Headers.TryGetValues("cf-mitigated", out var flags) &&
                flags.Contains("challenge", StringComparer.OrdinalIgnoreCase))
                return (status + " Vivarium no entregó la ficha solicitada.", [], true);
            if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase))
                return (status + " La respuesta no era HTML.", [], false);

            await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, timeout.Token);
            var html = await response.Content.ReadAsStringAsync(timeout.Token);
            var streams = ReadHtmlMedia(html, out var videos, out var mediaRefs);
            return ($"{status} Elementos de vídeo: {videos}. Referencias de vídeo: {mediaRefs}. Fuentes compatibles: {streams.Count}.", streams, false);
        }
        catch (HttpRequestException ex) { return ($"Ficha de Hope: fallo de consulta ({ex.HttpRequestError}).", [], false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return ("Ficha de Hope: tiempo de espera agotado.", [], false); }
    }

    internal static List<VivariumMovieStream> ReadHtmlMedia(string html, out int videos, out int mediaRefs)
    {
        videos = mediaRefs = 0;
        var streams = new List<VivariumMovieStream>();
        var seen = new HashSet<Uri>();
        bool inVideo = false;
        Uri documentBase = HopePage;
        bool hasBase = false;
        foreach (var (name, closing, attrs) in HDFullHtml.Elements(html))
        {
            if (name == "base" && !closing && !hasBase && Uri.TryCreate(HopePage, attrs.GetValueOrDefault("href"), out var basis))
            {
                documentBase = basis;
                hasBase = true;
            }
            if (name == "video") { inVideo = !closing; if (inVideo) videos++; }
            if (closing || !inVideo || name is not ("video" or "source") ||
                attrs.GetValueOrDefault("src") is not { Length: > 0 and <= 4096 } src) continue;
            mediaRefs++;
            if (!Uri.TryCreate(documentBase, src, out var url) || url.Scheme != "https" ||
                !url.IsDefaultPort || url.UserInfo.Length != 0 || url.Fragment.Length != 0 ||
                (url.IdnHost != HopePage.IdnHost && !url.IdnHost.EndsWith(".itsmeowenthankyouforyourservice.online", StringComparison.Ordinal))) continue;
            var mime = attrs.GetValueOrDefault("type")?.Split(';')[0].Trim().ToLowerInvariant();
            StreamType? format = mime switch
            {
                "video/mp4" => StreamType.Mp4,
                "application/vnd.apple.mpegurl" or "application/x-mpegurl" => StreamType.Hls,
                _ when url.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) => StreamType.Hls,
                _ when url.AbsolutePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) => StreamType.Mp4,
                _ => null
            };
            if (format.HasValue && streams.Count < 40 && seen.Add(url))
                streams.Add(new("Vivarium", "Calidad sin indicar", url, format.Value, null));
        }
        return streams;
    }

    private async Task<VivariumMovieResult> ReadEventsAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, HopeRequest);
            request.Headers.Accept.ParseAdd("text/event-stream");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var status = $"HTTP {(int)response.StatusCode}";
            if (!response.IsSuccessStatusCode)
                return new($"Vivarium respondió {status} al consultar /api/es.", []);
            var mime = response.Content.Headers.ContentType?.MediaType;
            if (mime != "text/event-stream")
                return new($"Vivarium respondió {status} con {mime ?? "tipo desconocido"}. Se esperaba un flujo de eventos.", []);

            await response.Content.LoadIntoBufferAsync(1024 * 1024, timeout.Token);
            var events = await response.Content.ReadAsStringAsync(timeout.Token);
            var parsed = ParseResponse(events);
            return parsed with { Message = $"{status}. {parsed.Message}" };
        }
        catch (HttpRequestException e)
        {
            return new($"No se pudo completar GET /api/es en vivarium.st ({e.HttpRequestError}).", []);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new("Vivarium no completó la consulta de fuentes en 15 segundos.", []);
        }
    }

    internal static VivariumMovieResult ParseResponse(string body)
    {
        var streams = new List<VivariumMovieStream>();
        var urls = new HashSet<Uri>();
        int events = 0, listed = 0, hls = 0, mp4 = 0, rejected = 0, errors = 0, malformed = 0;
        bool? ok = null, full = null;
        string? firstError = null;
        foreach (var block in body.ReplaceLineEndings("\n").Split("\n\n"))
        {
            var data = string.Join("\n", block.Split('\n').Where(l => l.StartsWith("data:", StringComparison.Ordinal))
                .Select(l => l[5..].TrimStart(' ')));
            if (data.Length == 0 || data == "[DONE]") continue;
            JsonDocument parsed;
            try { parsed = JsonDocument.Parse(data); }
            catch (JsonException) { malformed++; continue; }
            using var doc = parsed;
            events++;
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) continue;
            if (root.TryGetProperty("error", out var error))
            {
                errors++;
                firstError ??= Truncate(DiagnosticSecrets.Replace(
                    error.ValueKind == JsonValueKind.String ? error.GetString()! : error.ToString(), "[redactado]")
                    .ReplaceLineEndings(" "), 200);
            }
            ok = Flag(root, "ok") ?? ok;
            full = Flag(root, "full") ?? full;
            if (!root.TryGetProperty("streams", out var items) ||
                items.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in items.EnumerateArray())
            {
                listed++;
                if (item.ValueKind != JsonValueKind.Object) continue;
                var type = Field(item, "type");
                if (type == "hls") hls++;
                else if (type == "mp4") mp4++;
                else continue;
                var url = MediaUrl(type, Field(item, "url"));
                if (url is null) { rejected++; continue; }
                if (streams.Count < 40 && urls.Add(url))
                    streams.Add(new(Field(item, "provider") ?? Field(root, "provider") ?? "Vivarium",
                        Field(item, "quality") ?? "Calidad sin indicar", url,
                        type == "hls" ? StreamType.Hls : StreamType.Mp4, Field(item, "lang")));
            }
        }
        var summary = $"Eventos JSON: {events}. Fuentes anunciadas: {listed} (HLS: {hls}, MP4: {mp4}). " +
            $"URLs incompatibles: {rejected}. Eventos de error: {errors}. Bloques ilegibles: {malformed}.";
        if (ok.HasValue) summary += $" ok={ok}.";
        if (full.HasValue) summary += $" full={full}.";
        if (firstError is not null) summary += $" Primer error: {firstError}";
        return new(summary, streams);
    }

    private static string Truncate(string value, int limit) => value.Length <= limit ? value : value[..(limit - 1)] + "…";

    private static bool? Flag(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean() : null;

    private static Uri? MediaUrl(string type, string? route)
    {
        if (route is not { Length: > 0 and <= 4096 }) return null;
        if (type == "hls" && Regex.IsMatch(route, @"\A/api/c\?t=[A-Za-z0-9._~%+=/\-]+\z"))
            return new Uri("https://vivarium.st" + route);
        if (type == "mp4" && Uri.TryCreate(route, UriKind.Absolute, out var url) &&
            url.Scheme == "https" && url.IsDefaultPort && url.UserInfo.Length == 0 && url.Fragment.Length == 0 &&
            url.IdnHost.EndsWith(".itsmeowenthankyouforyourservice.online", StringComparison.Ordinal) &&
            url.AbsolutePath == "/c" && url.Query.StartsWith("?t=", StringComparison.Ordinal) && url.Query.Length > 3)
            return url;
        return null;
    }

    private static string? Field(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
