using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace StreamHub.Services;

/// <summary>
/// Comprueba si un servidor de inserción tiene de verdad el vídeo antes de ofrecerlo. Los reproductores construyen la
/// dirección con el id de TMDb y la abren aunque no tengan nada; estos tres publican la consulta que hace su propio
/// reproductor (medido el 23/12 con Astartes T2E1, Juego de tronos T1E1 y un capítulo inexistente):
/// VixSrc <c>/api/tv/{id}/{t}/{e}</c> (404 sin vídeo, responde al momento) y VidRock <c>/api/tv/...</c> (todas las
/// direcciones vacías; tarda unos 15 s, así que se espera poco y el resultado queda guardado para la siguiente vez).
/// VidZee no: su consulta de idiomas a veces da la lista vacía o un 520 con vídeos que sí tiene. El servidor sigue en
/// el selector; solo se marca «No disponible» (y no se elige solo) cuando el propio servidor dice que no lo tiene.
/// </summary>
internal static class EmbedAvailability
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly ConcurrentDictionary<string, (bool Missing, DateTimeOffset At)> Cache = new();
    private static readonly ConcurrentDictionary<string, Task<bool?>> Running = new();
    private static readonly TimeSpan Keep = TimeSpan.FromHours(3);

    /// <summary>Las pruebas lo apagan: usan títulos de ejemplo y no deben depender de la red.</summary>
    internal static bool Enabled { get; set; } = true;

    /// <summary>Marca de la opción cuyo servidor ha dicho que no tiene el vídeo: sigue en el selector como «No disponible».</summary>
    internal const string Unavailable = "No disponible";

    internal static bool IsUnavailable(PlaybackSource source) => source.Error == Unavailable;

    internal static bool Checks(string providerId) => Enabled && providerId is "vixsrc" or "vidrock";

    // Lo que el visor del escritorio ha visto: la página del servidor dijo que no tiene el vídeo (proveedor, título y capítulo).
    private static readonly ConcurrentDictionary<string, DateTimeOffset> Reported = new();

    private static string ReportKey(string providerId, string mediaType, int tmdbId, SourceEpisode? episode) =>
        FormattableString.Invariant($"{providerId}|{mediaType}|{tmdbId}|{episode?.Season}|{episode?.Number}");

    /// <summary>El reproductor abierto dijo que no tiene el vídeo: se recuerda 12 h para la web, la tele y el móvil.</summary>
    internal static void MarkMissing(string providerId, string mediaType, int tmdbId, SourceEpisode? episode)
    {
        if (tmdbId < 1 || mediaType is not ("movie" or "tv")) return;
        Reported[ReportKey(providerId, mediaType, tmdbId, episode)] = DateTimeOffset.UtcNow;
    }

    internal static bool ReportedMissing(string providerId, string mediaType, int tmdbId, SourceEpisode? episode) =>
        Reported.TryGetValue(ReportKey(providerId, mediaType, tmdbId, episode), out var at) &&
        DateTimeOffset.UtcNow - at < TimeSpan.FromHours(12);

    /// <summary>true solo si el servidor ha respondido que no tiene ese título o capítulo.</summary>
    internal static async Task<bool> MissingAsync(string providerId, string mediaType, int tmdbId, SourceEpisode? episode,
        CancellationToken ct)
    {
        if (Enabled && ReportedMissing(providerId, mediaType, tmdbId, episode)) return true;
        if (!Checks(providerId) || Address(providerId, mediaType, tmdbId, episode) is not { } url) return false;
        var key = url.AbsoluteUri;
        if (Cache.TryGetValue(key, out var known) && DateTimeOffset.UtcNow - known.At < Keep) return known.Missing;
        // La consulta sigue aunque se deje de esperar: si llega tarde, queda guardada para la próxima vez.
        var check = Running.GetOrAdd(key, _ => QueryAsync(providerId, url, key));
        var finished = await Task.WhenAny(check, Task.Delay(TimeSpan.FromSeconds(6), ct));
        ct.ThrowIfCancellationRequested();
        return finished == check && await check == true;
    }

    private static async Task<bool?> QueryAsync(string providerId, Uri url, string key)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            using var response = await Http.GetAsync(url, timeout.Token);
            var body = response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(timeout.Token) : "";
            var missing = Read(providerId, response.StatusCode, body);
            if (missing is { } value) Cache[key] = (value, DateTimeOffset.UtcNow);
            return missing;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return null; }
        finally { Running.TryRemove(key, out _); }
    }

    internal static Uri? Address(string providerId, string mediaType, int tmdbId, SourceEpisode? episode)
    {
        if (tmdbId < 1 || mediaType is not ("movie" or "tv") || (mediaType == "tv") != episode is not null) return null;
        var path = mediaType == "movie"
            ? tmdbId.ToString(CultureInfo.InvariantCulture)
            : FormattableString.Invariant($"{tmdbId}/{episode!.Season}/{episode.Number}");
        return providerId switch
        {
            "vixsrc" => new Uri($"https://vixsrc.to/api/{mediaType}/{path}"),
            "vidrock" => new Uri($"https://vidrock.net/api/{mediaType}/{path}"),
            _ => null
        };
    }

    /// <summary>true: no lo tiene; false: lo tiene; null: respuesta que no se entiende (se ofrece igual).</summary>
    internal static bool? Read(string providerId, HttpStatusCode status, string body)
    {
        if (providerId == "vixsrc" && status == HttpStatusCode.NotFound) return true;
        if ((int)status is < 200 or > 299) return null;
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            switch (providerId)
            {
                case "vixsrc":
                    return root.TryGetProperty("src", out var src) && src.ValueKind == JsonValueKind.String && src.GetString()!.Length > 0
                        ? false : null;
                case "vidrock":
                    var servers = root.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object).ToArray();
                    if (servers.Length == 0) return null;
                    return !servers.Any(p => p.Value.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String &&
                        u.GetString()!.Length > 0);
            }
        }
        catch (JsonException) { }
        return null;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        return client;
    }
}
