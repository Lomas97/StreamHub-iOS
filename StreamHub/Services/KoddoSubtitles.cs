using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Text.Json;

namespace StreamHub.Services;

/// <summary>
/// Catálogo de subtítulos de Koddo (el mismo que enseña su reproductor: decenas por título, con idioma y nombre) para
/// cualquier servidor. La ficha de Koddo se busca como en <see cref="KoddoSource"/> (título, año y cartel) y el catálogo se
/// pide a sus dominios de subtítulos con el Referer/Origin de koddo.to, como su página. Si ninguno responde, StreamHub
/// sigue con OpenSubtitles, SubDL y los demás.
/// </summary>
public sealed record KoddoSubtitle(int Index, string Lang, string Name, bool HearingImpaired, string Token);

public sealed class KoddoSubtitles(KoddoSourceAccess koddo, IHttpClientFactory clients, IServiceProvider services)
{
    // El móvil y las teles no siempre registran el registro de mensajes.
    private readonly ILogger? logger = services.GetService<ILogger<KoddoSubtitles>>();
    // Los de su lista de recambio (si uno cae, su página usa otro). Se recuerda el último que respondió.
    internal static readonly string[] Hosts =
        ["arachnidly.click", "arachnid.click", "arachnidapp.click", "exogenous.click", "galaxyly.click", "stellarly.click", "nebulaly.click", "getarachnid.click"];
    private static volatile string preferred = Hosts[0];
    private static readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyList<KoddoSubtitle> List, string Host)> Catalogs = new();
    private const int MaxFile = 2 * 1024 * 1024;

    public async Task<IReadOnlyList<KoddoSubtitle>> CatalogAsync(SourceQuery query, SourceEpisode? episode, CancellationToken ct)
    {
        if (query.MediaType is not ("movie" or "tv") || query.MediaType == "tv" && episode is null) return [];
        var key = $"{query.MediaType}|{query.TmdbId}|{query.Title}|{query.Year}|{episode?.Season}|{episode?.Number}";
        if (Catalogs.TryGetValue(key, out var saved) && DateTimeOffset.UtcNow - saved.At < TimeSpan.FromMinutes(30)) return saved.List;

        var title = await koddo.TitleIdAsync(query, ct);
        if (title is null) return [];
        var parameters = $"title={Uri.EscapeDataString(title)}&sv=3" +
            (episode is null ? "" : $"&season={episode.Season}&episode={episode.Number}");
        foreach (var host in new[] { preferred }.Concat(Hosts).Distinct())
        {
            try
            {
                using var json = await GetJsonAsync(host, $"https://{host}/subtitles/catalog?{parameters}", ct);
                if (json is null || !json.RootElement.TryGetProperty("subtitles", out var rows) || rows.ValueKind != JsonValueKind.Array) continue;
                var list = new List<KoddoSubtitle>();
                foreach (var row in rows.EnumerateArray())
                {
                    var token = row.TryGetProperty("t", out var t) ? t.GetString() : null;
                    var lang = row.TryGetProperty("lang", out var l) ? l.GetString()?.Trim().ToLowerInvariant() : null;
                    if (token is not { Length: > 10 and < 2000 } || lang is not { Length: > 1 and < 12 } ||
                        !token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') || !lang.All(c => char.IsAsciiLetter(c) || c == '-'))
                        continue;
                    var name = row.TryGetProperty("n", out var n) ? n.GetString() ?? "" : "";
                    name = Path.GetFileNameWithoutExtension(name).Replace('.', ' ').Replace('_', ' ').Trim();
                    list.Add(new(list.Count, lang, name.Length > 70 ? name[..70] : name,
                        row.TryGetProperty("m", out var m) && m.GetString() == "hi", token));
                    if (list.Count >= 200) break;
                }
                preferred = host;
                Catalogs[key] = (DateTimeOffset.UtcNow, list, host);
                return list;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or JsonException or InvalidDataException or OperationCanceledException or IOException)
            {
                logger?.LogDebug("Subtítulos de Koddo: {Host} no respondió ({Error}).", host, ex.GetType().Name);
            }
        }
        logger?.LogWarning("Subtítulos de Koddo: ninguno de sus dominios respondió; puede haber cambiado su lista.");
        return [];
    }

    public async Task<IReadOnlyList<SubtitleCue>> DownloadAsync(SourceQuery query, SourceEpisode? episode, KoddoSubtitle subtitle, CancellationToken ct)
    {
        var diskKey = $"koddo|{query.MediaType}|{query.TmdbId}|{episode?.Season}|{episode?.Number}|{subtitle.Lang}|{subtitle.Name}|{subtitle.Index}";
        if (SubtitleDiskCache.Read(diskKey) is { } cached) return cached;
        var key = $"{query.MediaType}|{query.TmdbId}|{query.Title}|{query.Year}|{episode?.Season}|{episode?.Number}";
        var host = Catalogs.TryGetValue(key, out var saved) ? saved.Host : preferred;
        using var client = clients.CreateClient(host);
        using var request = Request($"https://{host}/subtitles/proxy?t={Uri.EscapeDataString(subtitle.Token)}");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new InvalidDataException($"Koddo devolvió HTTP {(int)response.StatusCode} al descargar el subtítulo.");
        await response.Content.LoadIntoBufferAsync(MaxFile, ct);
        var cues = SubDlClient.ParseDownload(await response.Content.ReadAsByteArrayAsync(ct));
        if (cues.Count > 0) SubtitleDiskCache.Write(diskKey, cues);
        return cues;
    }

    /// <summary>El primero de Koddo en ese idioma (sin los de sordos si hay otros), o nada.</summary>
    public async Task<IReadOnlyList<SubtitleCue>> FindAsync(SourceQuery query, SourceEpisode? episode, string language, CancellationToken ct)
    {
        var list = await CatalogAsync(query, episode, ct);
        foreach (var item in list.Where(item => item.Lang.Split('-')[0] == language).OrderBy(item => item.HearingImpaired).Take(3))
        {
            try
            {
                var cues = await DownloadAsync(query, episode, item, ct);
                if (cues.Count > 0) return cues;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or InvalidDataException or IOException) { }
        }
        return [];
    }

    private async Task<JsonDocument?> GetJsonAsync(string host, string url, CancellationToken ct)
    {
        using var client = clients.CreateClient(host);
        using var request = Request(url);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return null;
        await response.Content.LoadIntoBufferAsync(MaxFile, ct);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    private static HttpRequestMessage Request(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Referrer = new Uri("https://koddo.to/");
        request.Headers.TryAddWithoutValidation("Origin", "https://koddo.to");
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
        return request;
    }
}

/// <summary>La búsqueda de la ficha de Koddo (la de su servidor), para sus subtítulos.</summary>
public sealed class KoddoSourceAccess(IServiceProvider services)
{
    public async Task<string?> TitleIdAsync(SourceQuery query, CancellationToken ct)
    {
        var source = services.GetRequiredService<KoddoSource>();
        var matches = await source.SearchAsync(query, ct);
        var locator = matches.FirstOrDefault()?.Locator?.Split('/');
        return locator is { Length: 2 } && locator[1].Length is > 3 and < 20 && locator[1].All(char.IsAsciiLetterOrDigit) ? locator[1] : null;
    }
}
