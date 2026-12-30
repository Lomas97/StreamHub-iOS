using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;

namespace StreamHub.Services;

public sealed class SubDlClient(IHttpClientFactory clients, IConfiguration configuration, IMemoryCache? cache = null,
    RemoteConfiguration? remote = null)
{
    private const int MaxFile = 2 * 1024 * 1024;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private static readonly Encoding Windows1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;
    internal const string SearchHost = "api.subdl.com";
    internal const string DownloadHost = "dl.subdl.com";
    public bool Configured => !string.IsNullOrWhiteSpace(configuration["SubDL:ApiKey"]);
    public bool Enabled => IsAvailable(remote?.For("subdl"));

    private bool IsAvailable(RemoteServicePolicy? policy) => Configured &&
        (policy is null || remote!.IsAvailable(policy, enabledByDefault: true, userEnabled: null));

    public async Task<string> CheckAccountAsync(CancellationToken ct)
    {
        if (!Configured)
            return "Falta configurar la clave de SubDL.";

        try
        {
            using var client = clients.CreateClient(SearchHost);
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{SearchHost}/api/v2/me");
            request.Headers.Authorization = new("Bearer", configuration["SubDL:ApiKey"]!.Trim());
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            return response.StatusCode switch
            {
                System.Net.HttpStatusCode.OK => "SubDL aceptó la clave.",
                System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden =>
                    $"SubDL rechazó el acceso (HTTP {(int)response.StatusCode}).",
                _ => $"SubDL respondió HTTP {(int)response.StatusCode} al comprobar la cuenta."
            };
        }
        catch (HttpRequestException)
        {
            return "StreamHub no pudo conectar con SubDL.";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return "SubDL agotó el tiempo de espera.";
        }
    }

    public async Task<IReadOnlyList<SubtitleCue>> FindAsync(SourceQuery query, SourceEpisode? episode, CancellationToken ct,
        string language = "es")
    {
        var policy = remote?.For("subdl");
        if (!IsAvailable(policy) || query.TmdbId is not > 0 || query.MediaType is not ("movie" or "tv") ||
            query.MediaType == "tv" && episode is null)
            return [];
        var searchEndpoint = policy?.Endpoint ?? RemoteServiceEndpoints.SubDlSearch;
        var cacheKey = (nameof(SubDlClient), searchEndpoint, query.MediaType, query.TmdbId, episode, language);
        if (cache is not null && cache.TryGetValue<IReadOnlyList<SubtitleCue>>(cacheKey, out var stored) && stored is not null)
            return stored;
        var diskKey = $"subdl|{query.MediaType}|{query.TmdbId}|{episode?.Season}|{episode?.Number}|{language}";
        if (SubtitleDiskCache.Read(diskKey) is { } saved)
        {
            cache?.Set(cacheKey, saved, TimeSpan.FromMinutes(30));
            return saved;
        }

        var apiKey = configuration["SubDL:ApiKey"]!.Trim();
        var parameters = new Dictionary<string, string?>
        {
            ["api_key"] = apiKey,
            ["tmdb_id"] = query.TmdbId.Value.ToString(CultureInfo.InvariantCulture),
            ["type"] = query.MediaType,
            ["languages"] = language.ToUpperInvariant(),
            ["subs_per_page"] = "5",
            ["unpack"] = "1",
            ["client"] = "custom_integration"
        };
        if (episode is not null)
        {
            parameters["season_number"] = episode.Season.ToString(CultureInfo.InvariantCulture);
            parameters["episode_number"] = episode.Number.ToString(CultureInfo.InvariantCulture);
        }

        using var timeout = policy is null ? null : CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (policy is not null) timeout!.CancelAfter(TimeSpan.FromSeconds(policy.TimeoutSeconds));
        var requestToken = timeout?.Token ?? ct;
        var endpoint = QueryHelpers.AddQueryString(searchEndpoint, parameters);
        using var search = clients.CreateClient(SearchHost);
        using var response = await search.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, requestToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidDataException($"SubDL devolvió HTTP {(int)response.StatusCode} al buscar.");
        await response.Content.LoadIntoBufferAsync(MaxFile, requestToken);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(requestToken));
        if (!json.RootElement.TryGetProperty("status", out var success) || success.ValueKind != JsonValueKind.True)
            throw new InvalidDataException("SubDL no aceptó la búsqueda.");

        using var download = clients.CreateClient(DownloadHost);
        var files = Candidates(json.RootElement, episode).Select(value => DownloadUri(value, apiKey))
            .OfType<Uri>().Distinct().Take(5).ToArray();
        int? downloadFailure = null;
        foreach (var fileUrl in files)
        {
            using var file = await download.GetAsync(fileUrl, HttpCompletionOption.ResponseHeadersRead, requestToken);
            if (!file.IsSuccessStatusCode)
            {
                downloadFailure = (int)file.StatusCode;
                // Límite diario de descargas: los demás archivos darían lo mismo (y cada intento cuenta).
                if (file.StatusCode == System.Net.HttpStatusCode.TooManyRequests) break;
                continue;
            }
            await file.Content.LoadIntoBufferAsync(MaxFile, requestToken);
            var bytes = await file.Content.ReadAsByteArrayAsync(requestToken);
            IReadOnlyList<SubtitleCue> cues;
            try
            {
                cues = ParseDownload(bytes);
            }
            catch (InvalidDataException)
            {
                continue;
            }
            if (cues.Count > 0)
            {
                cache?.Set(cacheKey, cues, TimeSpan.FromMinutes(30));
                SubtitleDiskCache.Write(diskKey, cues);
                return cues;
            }
        }
        if (downloadFailure == 429)
            throw new InvalidDataException("SubDL tiene subtítulos, pero hoy ya se han usado sus 50 descargas gratis (se renuevan a la 1:00).");
        if (downloadFailure is { } status)
            throw new InvalidDataException($"SubDL encontró archivos, pero la descarga devolvió HTTP {status}.");
        if (files.Length > 0)
            throw new InvalidDataException("SubDL devolvió archivos, pero ninguno contenía subtítulos SRT o VTT utilizables.");
        return [];
    }

    private static Uri? DownloadUri(string value, string apiKey)
    {
        var origin = new Uri($"https://{DownloadHost}/");
        return Uri.TryCreate(origin, value, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
            uri.IdnHost == DownloadHost && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
            AllowedDownloadQuery(uri, apiKey) && uri.Fragment.Length == 0 &&
            Regex.IsMatch(uri.AbsolutePath, @"\A/subtitle/(?:[A-Za-z0-9_-]{1,80}/[A-Za-z0-9_-]{1,80}|[0-9]+-[0-9]+\.zip)\z")
            ? uri : null;
    }

    private static bool AllowedDownloadQuery(Uri uri, string apiKey)
    {
        if (uri.Query.Length == 0) return true;
        var query = QueryHelpers.ParseQuery(uri.Query);
        return query.Count == 1 && query.TryGetValue("api_key", out var value) &&
            value.Count == 1 && string.Equals(value[0], apiKey, StringComparison.Ordinal);
    }

    private static IEnumerable<string> Candidates(JsonElement root, SourceEpisode? episode)
    {
        if (!root.TryGetProperty("subtitles", out var matches) || matches.ValueKind != JsonValueKind.Array)
            yield break;
        foreach (var match in matches.EnumerateArray())
        {
            if (match.ValueKind != JsonValueKind.Object)
                continue;
            var season = episode?.Season.ToString(CultureInfo.InvariantCulture);
            var number = episode?.Number.ToString(CultureInfo.InvariantCulture);
            if (match.TryGetProperty("unpack_files", out var files) && files.ValueKind == JsonValueKind.Array)
                foreach (var file in files.EnumerateArray())
                    if ((episode is null || Text(file, "season") == season && Text(file, "episode") == number) &&
                        Text(file, "url") is { Length: > 0 } unpacked)
                        yield return unpacked;
            var from = Text(match, "episode_from");
            var until = Text(match, "episode_end");
            var isPack = match.TryGetProperty("full_season", out var pack) && pack.ValueKind == JsonValueKind.True;
            var exactEpisode = Text(match, "season") == season && !isPack &&
                (from == number && until == number ||
                 from.Length == 0 && until.Length == 0 && Text(match, "episode") == number);
            if ((episode is null || exactEpisode) && Text(match, "url") is { Length: > 0 } archive)
                yield return archive;
        }
    }

    private static string Text(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) ? value.ToString() : "";

    internal static IReadOnlyList<SubtitleCue> ParseDownload(byte[] bytes)
    {
        if (bytes.Length > MaxFile)
            return [];
        var zipped = bytes.AsSpan().StartsWith(new byte[] { 0x50, 0x4b, 0x03, 0x04 });
        if (!zipped)
            return ParseTextFile(new MemoryStream(bytes));
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var entries = archive.Entries.Where(entry => entry.Length is > 0 and <= MaxFile &&
            Path.GetExtension(entry.Name).ToLowerInvariant() is ".srt" or ".vtt").Take(2).ToArray();
        if (entries.Length != 1)
            return [];
        return ParseTextFile(entries[0].Open());
    }

    private static IReadOnlyList<SubtitleCue> ParseTextFile(Stream stream)
    {
        using var input = stream;
        using var buffer = new MemoryStream();
        Span<byte> chunk = stackalloc byte[4096];
        int count;
        while ((count = input.Read(chunk)) > 0)
        {
            if (buffer.Length + count > MaxFile)
                return [];
            buffer.Write(chunk[..count]);
        }

        buffer.Position = 0;
        using var reader = new StreamReader(buffer, StrictUtf8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        try { return Parse(reader.ReadToEnd()); }
        catch (DecoderFallbackException)
        {
            return Parse(Windows1252.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
        }
    }

    internal static IReadOnlyList<SubtitleCue> Parse(string text)
    {
        var cues = new List<SubtitleCue>();
        foreach (var block in Regex.Split(text.Replace("\r\n", "\n").Replace('\r', '\n'), @"\n[ \t]*\n"))
        {
            var timing = Regex.Match(block, @"(?m)^(?<start>(?:\d{1,2}:)?\d{2}:\d{2}[.,]\d{3})\s+-->\s+(?<end>(?:\d{1,2}:)?\d{2}:\d{2}[.,]\d{3})[^\n]*\n");
            if (!timing.Success || !TrySeconds(timing.Groups["start"].Value, out var start) ||
                !TrySeconds(timing.Groups["end"].Value, out var end) || end <= start)
                continue;
            var line = System.Net.WebUtility.HtmlDecode(Regex.Replace(block[(timing.Index + timing.Length)..], "<[^>]*>", "")).Trim();
            if (line.Length is > 0 and <= 800)
                cues.Add(new(start, end, line));
            if (cues.Count >= 5000)
                break;
        }
        return cues.OrderBy(cue => cue.Start).ToArray();
    }

    internal static string WebVttUrl(IReadOnlyList<SubtitleCue> cues, double offset)
    {
        var vtt = new StringBuilder("WEBVTT\n\n");
        offset = double.IsFinite(offset) ? Math.Clamp(offset, -30, 30) : 0;
        foreach (var cue in cues)
        {
            var end = cue.End + offset;
            if (end <= 0) continue;
            var start = Math.Max(0, cue.Start + offset);
            vtt.Append(Timestamp(start)).Append(" --> ").AppendLine(Timestamp(end))
                .AppendLine(cue.Text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")).AppendLine();
        }
        return "data:text/vtt;charset=utf-8;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(vtt.ToString()));
    }

    private static string Timestamp(double seconds) =>
        TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);

    private static bool TrySeconds(string value, out double seconds)
    {
        var timestamp = value.Replace(',', '.');
        if (timestamp.Count(character => character == ':') == 1)
            timestamp = "00:" + timestamp;
        var valid = TimeSpan.TryParseExact(timestamp, @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture, out var duration);
        seconds = duration.TotalSeconds;
        return valid;
    }
}

public sealed record SubtitleCue(double Start, double End, string Text);
