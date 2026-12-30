using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;

namespace StreamHub.Services;

public sealed record OpenSubtitle(int FileId, string Release, string Language, bool HearingImpaired, bool Automatic)
{
    public string Label => $"OpenSubtitles · {Release}" +
        (HearingImpaired ? " · SDH" : "") + (Automatic ? " · traducción automática" : "");
}

internal sealed class OpenSubtitleFileException(string message) : IOException(message);

public sealed class OpenSubtitlesClient(IHttpClientFactory clients, IConfiguration configuration, IMemoryCache cache,
    RemoteConfiguration? remote = null)
{
    internal const string ApiHost = "api.opensubtitles.com";
    internal const string FileHost = "www.opensubtitles.com";
    private const int MaxSize = 2 * 1024 * 1024;
    private readonly SemaphoreSlim login = new(1);
    public bool Configured => !string.IsNullOrWhiteSpace(configuration["OpenSubtitles:ApiKey"]);
    public bool Enabled => IsAvailable(remote?.For("opensubtitles"));

    private bool IsAvailable(RemoteServicePolicy? policy) =>
        Configured &&
        (policy is null || remote!.IsAvailable(policy, enabledByDefault: true, userEnabled: null));

    private static CancellationTokenSource? Limit(RemoteServicePolicy? policy, CancellationToken ct)
    {
        if (policy is null) return null;
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(policy.TimeoutSeconds));
        return timeout;
    }

    public async Task<IReadOnlyList<OpenSubtitle>> SearchAsync(SourceQuery query, SourceEpisode? episode,
        string language, CancellationToken ct)
    {
        var policy = remote?.For("opensubtitles");
        if (!IsAvailable(policy) || query.MediaType is not ("movie" or "tv") || (query.MediaType == "tv") != (episode is not null))
            return [];
        var parameters = new Dictionary<string, string?>
        {
            ["type"] = episode is null ? "movie" : "episode",
            ["languages"] = language,
            ["foreign_parts_only"] = "exclude"
        };
        if (query.TmdbId is > 0)
            parameters[episode is null ? "tmdb_id" : "parent_tmdb_id"] =
                query.TmdbId.Value.ToString(CultureInfo.InvariantCulture);
        else if (query.ImdbId is { Length: > 2 } imdb && imdb.StartsWith("tt", StringComparison.Ordinal) &&
            imdb[2..].All(char.IsAsciiDigit))
            parameters[episode is null ? "imdb_id" : "parent_imdb_id"] = imdb[2..];
        else
            return [];
        if (episode is not null)
        {
            parameters["season_number"] = episode.Season.ToString(CultureInfo.InvariantCulture);
            parameters["episode_number"] = episode.Number.ToString(CultureInfo.InvariantCulture);
        }
        var absolute = QueryHelpers.AddQueryString(policy?.Endpoint ?? RemoteServiceEndpoints.OpenSubtitlesSearch, parameters);
        using var timeout = Limit(policy, ct);
        var result = await CallAsync(HttpMethod.Get, new Uri(absolute), null, null, timeout?.Token ?? ct, "buscar");
        if (!result.TryGetProperty("data", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("OpenSubtitles devolvió una lista inesperada.");

        var matches = new List<OpenSubtitle>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("attributes", out var item) ||
                Text(item, "language") != language || !item.TryGetProperty("files", out var files) ||
                files.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var file in files.EnumerateArray())
            {
                if (file.ValueKind != JsonValueKind.Object || !file.TryGetProperty("file_id", out var id) ||
                    id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var fileId) || fileId < 1)
                    continue;
                var title = Text(item, "release");
                if (title.Length == 0) title = Text(file, "file_name");
                if (title.Length == 0) title = $"Archivo {fileId}";
                matches.Add(new(fileId, title, language, Flag(item, "hearing_impaired"),
                    Flag(item, "machine_translated") || Flag(item, "ai_translated")));
            }
        }

        return matches.DistinctBy(item => item.FileId).OrderBy(item => item.Automatic)
            .ThenBy(item => item.HearingImpaired).Take(12).ToArray();
    }

    public async Task<IReadOnlyList<SubtitleCue>> DownloadAsync(OpenSubtitle subtitle, CancellationToken ct)
    {
        var policy = remote?.For("opensubtitles");
        if (!IsAvailable(policy)) return [];
        var key = (nameof(OpenSubtitlesClient), subtitle.FileId);
        if (cache.TryGetValue<IReadOnlyList<SubtitleCue>>(key, out var saved) && saved is not null)
            return saved;
        if (SubtitleDiskCache.Read("opensubtitles|" + subtitle.FileId) is { } stored)
        {
            cache.Set(key, stored, TimeSpan.FromMinutes(30));
            return stored;
        }
        using var timeout = Limit(policy, ct);
        var requestToken = timeout?.Token ?? ct;
        var token = await TokenAsync(requestToken);
        var reply = await CallAsync(HttpMethod.Post, new Uri($"https://{ApiHost}/api/v1/download"),
            new { file_id = subtitle.FileId }, token, requestToken, "pedir la descarga");
        if (!Uri.TryCreate(Text(reply, "link"), UriKind.Absolute, out var url) || !IsDownload(url))
            throw new OpenSubtitleFileException("OpenSubtitles no devolvió un enlace de descarga autorizado para esa versión.");

        using var client = clients.CreateClient(FileHost);
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, requestToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            throw new OpenSubtitleFileException($"OpenSubtitles devolvió HTTP {(int)response.StatusCode} para ese archivo.");
        CheckStatus(response.StatusCode, "descargar el archivo");
        await response.Content.LoadIntoBufferAsync(MaxSize, requestToken);
        var file = await response.Content.ReadAsByteArrayAsync(requestToken);
        IReadOnlyList<SubtitleCue> cues;
        try { cues = SubDlClient.ParseDownload(file); }
        catch (InvalidDataException) { cues = []; }
        if (cues.Count == 0)
            throw new OpenSubtitleFileException("El archivo descargado de OpenSubtitles no contiene subtítulos utilizables.");
        cache.Set(key, cues, TimeSpan.FromMinutes(30));
        SubtitleDiskCache.Write("opensubtitles|" + subtitle.FileId, cues);
        return cues;
    }

    private async Task<string> TokenAsync(CancellationToken ct)
    {
        var fixedToken = configuration["OpenSubtitles:Token"];
        if (!string.IsNullOrWhiteSpace(fixedToken))
            return fixedToken.Trim();
        var username = configuration["OpenSubtitles:Username"];
        var password = configuration["OpenSubtitles:Password"];
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            throw new InvalidDataException("OpenSubtitles requiere cuenta o token para descargar.");

        await login.WaitAsync(ct);
        try
        {
            if (cache.TryGetValue<string>("OpenSubtitles:Session", out var cached) && cached is not null)
                return cached;
            var result = await CallAsync(HttpMethod.Post, new Uri($"https://{ApiHost}/api/v1/login"),
                new { username, password }, null, ct, "iniciar sesión");
            var token = Text(result, "token");
            if (token.Length == 0)
                throw new InvalidDataException("OpenSubtitles no devolvió una sesión válida.");
            cache.Set("OpenSubtitles:Session", token, TimeSpan.FromHours(12));
            return token;
        }
        finally
        {
            login.Release();
        }
    }

    private async Task<JsonElement> CallAsync(HttpMethod method, Uri url, object? body, string? token, CancellationToken ct, string operation = "consultar la API")
    {
        using var client = clients.CreateClient(ApiHost);
        for (var hop = 0; hop < 3; hop++)
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Add("Api-Key", configuration["OpenSubtitles:ApiKey"]!.Trim());
            request.Headers.UserAgent.ParseAdd("StreamHub/1.0");
            if (token is not null)
                request.Headers.Authorization = new("Bearer", token);
            if (body is not null)
                request.Content = JsonContent.Create(body);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (method == HttpMethod.Get && (int)response.StatusCode is >= 300 and < 400 &&
                response.Headers.Location is { } redirect && Uri.TryCreate(url, redirect, out var destination) &&
                destination.Scheme == "https" && destination.IdnHost == ApiHost && destination.IsDefaultPort &&
                destination.UserInfo.Length == 0)
            {
                url = destination;
                continue;
            }
            // Fallos pasajeros de su API (503) o el límite de 1 inicio de sesión por segundo: se repite una vez.
            if (hop == 0 && (response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway ||
                response.StatusCode == HttpStatusCode.TooManyRequests && url.AbsolutePath.EndsWith("/login", StringComparison.Ordinal)))
            {
                await Task.Delay(1500, ct);
                continue;
            }
            if (token is not null && response.StatusCode == HttpStatusCode.Unauthorized)
                cache.Remove("OpenSubtitles:Session");
            // Sin descargas que le queden hoy (20 al día con cuenta gratuita), OpenSubtitles responde 406 o 503 al pedirla.
            if (operation == "pedir la descarga" && response.StatusCode is HttpStatusCode.NotAcceptable or HttpStatusCode.ServiceUnavailable)
                throw new InvalidDataException("OpenSubtitles tiene subtítulos, pero hoy ya se han usado sus 20 descargas (se renuevan a la 1:00).");
            CheckStatus(response.StatusCode, operation);
            await response.Content.LoadIntoBufferAsync(MaxSize, ct);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return json.RootElement.Clone();
        }
        throw new InvalidDataException("OpenSubtitles devolvió demasiadas redirecciones.");
    }

    private static bool IsDownload(Uri url) => url.Scheme == "https" && url.IdnHost == FileHost &&
        url.IsDefaultPort && url.UserInfo.Length == 0 && url.AbsolutePath.StartsWith("/download/", StringComparison.Ordinal);

    private static void CheckStatus(HttpStatusCode status, string operation)
    {
        if ((int)status is >= 200 and < 300) return;
        var explanation = status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Acceso rechazado.",
            HttpStatusCode.TooManyRequests => "Límite de peticiones o descargas alcanzado.",
            _ => ""
        };
        throw new InvalidDataException($"OpenSubtitles devolvió HTTP {(int)status} al {operation}. {explanation}".Trim());
    }

    private static string Text(JsonElement node, string property) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static bool Flag(JsonElement node, string property) =>
        node.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;
}
