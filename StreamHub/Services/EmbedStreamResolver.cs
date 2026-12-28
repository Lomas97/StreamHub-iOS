using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;

namespace StreamHub.Services;

internal sealed record ExtractedMedia(Uri Url, StreamType Format, bool NeedsReferer);

/// <summary>
/// Intenta sacar el video directo (HLS o MP4) de una pagina incrustada para reproducirlo con el reproductor propio
/// de StreamHub. Soporta DoodStream/Vidmoly con sus resolvedores y, de forma generica, paginas que publican su
/// fuente en HTML/JS o en un script Packer (Dr0pstream, Superplayer, Mixdrop...). Nunca resuelve captchas ni
/// verificaciones: si la pagina pide una, se deja el reproductor oficial como alternativa.
/// </summary>
internal sealed partial class EmbedStreamResolver(HttpClient http, DoodResolver dood, VidmolyResolver vidmoly,
    ILogger<EmbedStreamResolver> logger)
{
    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    private const int MaxHtmlBytes = 2 * 1024 * 1024;
    private static readonly TimeSpan SuccessTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FailureTtl = TimeSpan.FromMinutes(2);
    private static readonly ConcurrentDictionary<string, CacheEntry> Cache = new(StringComparer.Ordinal);
    private static readonly string[] SkippedHosts =
    [
        "youtube.com", "youtu.be", "wowpresentsplus.com", "wow.tv", "hqq.tv", "netu.tv", "netu.ac",
        "mega.nz", "drive.google.com", "vimeo.com", "dailymotion.com"
    ];

    internal async Task<ExtractedMedia?> ResolveAsync(Uri embed, CancellationToken ct)
    {
        if (!IsPublicHttps(embed) || IsSkipped(embed)) return null;
        var key = embed.AbsoluteUri;
        if (Cache.TryGetValue(key, out var cached) && cached.Expires > DateTimeOffset.UtcNow)
            return cached.Result;

        var result = await ResolveUncachedAsync(embed, ct);
        Cache[key] = new CacheEntry(DateTimeOffset.UtcNow + (result is null ? FailureTtl : SuccessTtl), result);
        if (Cache.Count > 512)
        {
            var cutoff = DateTimeOffset.UtcNow;
            foreach (var entry in Cache.Where(pair => pair.Value.Expires <= cutoff).Take(128))
                Cache.TryRemove(entry.Key, out _);
        }
        return result;
    }

    private async Task<ExtractedMedia?> ResolveUncachedAsync(Uri embed, CancellationToken ct)
    {
        try
        {
            if (DoodResolver.Handles(embed))
            {
                var video = await dood.ResolveAsync(embed, ct);
                return video is null ? null : new ExtractedMedia(video, StreamType.Mp4, NeedsReferer: false);
            }
            if (VidmolyResolver.Handles(embed))
            {
                var stream = await vidmoly.ResolveAsync(embed, ct);
                return stream is null ? null : new ExtractedMedia(stream, StreamType.Hls, NeedsReferer: false);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, embed);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml,application/javascript;q=0.9,*/*;q=0.8");
            request.Headers.Referrer = embed;
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return null;
            if (response.Headers.TryGetValues("cf-mitigated", out var mitigated) &&
                mitigated.Any(value => value.Contains("challenge", StringComparison.OrdinalIgnoreCase))) return null;

            var finalUrl = response.RequestMessage?.RequestUri ?? embed;
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (contentType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) &&
                IsPublicHttps(finalUrl))
                return new ExtractedMedia(finalUrl, StreamType.Hls, NeedsReferer: true);
            if (contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) &&
                finalUrl.AbsolutePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) && IsPublicHttps(finalUrl))
                return new ExtractedMedia(finalUrl, StreamType.Mp4, NeedsReferer: true);

            if (contentType.Length > 0 && !contentType.Contains("html", StringComparison.OrdinalIgnoreCase) &&
                !contentType.Contains("javascript", StringComparison.OrdinalIgnoreCase) &&
                !contentType.Contains("text/plain", StringComparison.OrdinalIgnoreCase) &&
                !contentType.Contains("json", StringComparison.OrdinalIgnoreCase))
                return null;

            await response.Content.LoadIntoBufferAsync(MaxHtmlBytes, ct);
            var html = await response.Content.ReadAsStringAsync(ct);
            if (html.Length == 0) return null;
            if (LooksLikeChallengePage(response, html)) return null;

            var media = ExtractMedia(html, embed).FirstOrDefault();
            if (media is null) return null;
            return new ExtractedMedia(media.Url, media.Format, NeedsReferer: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException or
            OperationCanceledException or RegexMatchTimeoutException)
        {
            if (!ct.IsCancellationRequested)
                logger.LogDebug("No se pudo extraer el video de {Host}: {Type}", embed.IdnHost, ex.GetType().Name);
            return null;
        }
    }

    private static bool LooksLikeChallengePage(HttpResponseMessage response, string html)
    {
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.ServiceUnavailable) return true;
        return html.Contains("challenges.cloudflare.com", StringComparison.OrdinalIgnoreCase) ||
               html.Contains("cf-browser-verification", StringComparison.OrdinalIgnoreCase) ||
               html.Contains("h-captcha", StringComparison.OrdinalIgnoreCase) ||
               html.Contains("g-recaptcha", StringComparison.OrdinalIgnoreCase) ||
               html.Contains("just a moment", StringComparison.OrdinalIgnoreCase) && html.Contains("cloudflare", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsSkipped(Uri embed) =>
        SkippedHosts.Any(host => embed.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase) ||
            embed.IdnHost.EndsWith("." + host, StringComparison.OrdinalIgnoreCase));

    internal static bool ShouldAttempt(PlaybackSource option) =>
        option is { Mode: PlaybackMode.Embed, Url: { } url } && IsPublicHttps(url) && !IsSkipped(url) &&
        option.SourceId != "wow";

    internal static bool IsPublicHttps(Uri url) =>
        url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort && url.UserInfo.Length == 0 &&
        url.HostNameType == UriHostNameType.Dns && url.IdnHost.Contains('.') &&
        !url.IdnHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
        !url.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
        !url.IdnHost.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) &&
        !IPAddress.TryParse(url.Host, out _) && url.AbsoluteUri.Length <= 2048;

    internal static IReadOnlyList<ExtractedMedia> ExtractMedia(string html, Uri embed)
    {
        var combined = new StringBuilder(html.Length + 1024);
        combined.Append(NormalizeText(html));
        foreach (var unpacked in UnpackAll(html))
        {
            combined.Append('\n');
            combined.Append(NormalizeText(unpacked));
        }
        var text = combined.ToString();
        var found = new List<ExtractedMedia>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? raw, StreamType? hint = null)
        {
            if (!TryNormalizeCandidate(raw, embed, out var url)) return;
            var key = url.AbsoluteUri;
            if (!seen.Add(key)) return;
            var format = hint ?? (url.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
                url.AbsolutePath.Contains("m3u8", StringComparison.OrdinalIgnoreCase) ? StreamType.Hls : StreamType.Mp4);
            found.Add(new ExtractedMedia(url, format, NeedsReferer: true));
        }

        foreach (Match match in RawMediaUrl().Matches(text))
            Add(match.Value);
        foreach (Match match in SourceFile().Matches(text))
            Add(match.Groups["url"].Value);
        foreach (Match match in MixdropUrl().Matches(text))
            Add(match.Groups["url"].Value, StreamType.Mp4);
        return found.OrderBy(item => item.Format == StreamType.Hls ? 0 : 1).ToArray();
    }

    private static string NormalizeText(string value) => value
        .Replace("\\/", "/", StringComparison.Ordinal)
        .Replace("\\u0026", "&", StringComparison.OrdinalIgnoreCase)
        .Replace("\\u002F", "/", StringComparison.OrdinalIgnoreCase)
        .Replace("&amp;", "&", StringComparison.OrdinalIgnoreCase)
        .Replace("&#38;", "&", StringComparison.Ordinal)
        .Replace("&#x26;", "&", StringComparison.OrdinalIgnoreCase);

    private static bool TryNormalizeCandidate(string? raw, Uri embed, out Uri url)
    {
        url = null!;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var value = raw.Trim().Trim('\'', '"');
        if (value.StartsWith("//", StringComparison.Ordinal)) value = "https:" + value;
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            value = "https://" + value[7..];
        if (!Uri.TryCreate(embed, value, out var resolved) || !IsPublicHttps(resolved)) return false;
        var path = resolved.AbsolutePath;
        var isMedia = path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".m4v", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/hls/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("master.m3u8", StringComparison.OrdinalIgnoreCase);
        if (!isMedia) return false;
        url = resolved;
        return true;
    }

    internal static IReadOnlyList<string> UnpackAll(string html)
    {
        var results = new List<string>();
        var index = 0;
        while (index < html.Length)
        {
            var start = html.IndexOf("function(p,a,c,k,e,", index, StringComparison.OrdinalIgnoreCase);
            if (start < 0) break;
            index = start + 10;
            if (TryUnpackAt(html, start, out var unpacked, out var consumed))
            {
                results.Add(unpacked);
                index = Math.Max(index, consumed);
            }
        }
        return results;
    }

    private static bool TryUnpackAt(string text, int functionStart, out string unpacked, out int consumed)
    {
        unpacked = "";
        consumed = functionStart;
        var brace = text.IndexOf('{', functionStart);
        if (brace < 0) return false;
        var bodyEnd = MatchDelimiter(text, brace, '{', '}');
        if (bodyEnd < 0) return false;
        var open = bodyEnd + 1;
        while (open < text.Length && char.IsWhiteSpace(text[open])) open++;
        if (open >= text.Length || text[open] != '(') return false;
        var close = MatchDelimiter(text, open, '(', ')');
        if (close < 0) return false;
        consumed = close + 1;
        var args = SplitArguments(text[(open + 1)..close]);
        if (args.Count < 4) return false;
        if (!TryReadJsString(args[0], out var p)) return false;
        if (!int.TryParse(args[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var a) || a < 2 || a > 62) return false;
        if (!int.TryParse(args[2].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var c) || c < 0 || c > 100000) return false;
        if (!TryReadJsString(args[3], out var kText)) return false;
        var words = kText.Split('|');
        if (words.Length == 0) return false;

        for (var word = Math.Min(c, words.Length) - 1; word >= 0; word--)
        {
            if (word >= words.Length || words[word].Length == 0) continue;
            var token = EncodeWord(word, a);
            if (token.Length == 0) continue;
            try
            {
                p = Regex.Replace(p, $@"\b{Regex.Escape(token)}\b", _ => words[word], RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(500));
            }
            catch (RegexMatchTimeoutException) { return false; }
        }
        unpacked = p;
        return true;
    }

    private static string EncodeWord(int value, int radix)
    {
        if (value == 0) return "0";
        var builder = new StringBuilder();
        while (value > 0)
        {
            var digit = value % radix;
            value /= radix;
            builder.Insert(0, digit > 35 ? (char)(digit + 29) : (char)(digit < 10 ? '0' + digit : 'a' + digit - 10));
        }
        return builder.ToString();
    }

    private static List<string> SplitArguments(string text)
    {
        var result = new List<string>();
        var start = 0;
        var depth = 0;
        char quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quote != '\0')
            {
                if (ch == '\\') { i++; continue; }
                if (ch == quote) quote = '\0';
                continue;
            }
            if (ch is '\'' or '"') { quote = ch; continue; }
            if (ch is '(' or '[' or '{') depth++;
            else if (ch is ')' or ']' or '}') depth--;
            else if (ch == ',' && depth == 0)
            {
                result.Add(text[start..i].Trim());
                start = i + 1;
            }
        }
        if (start <= text.Length) result.Add(text[start..].Trim());
        return result;
    }

    private static int MatchDelimiter(string text, int openIndex, char open, char close)
    {
        var depth = 0;
        char quote = '\0';
        for (var i = openIndex; i < text.Length; i++)
        {
            var ch = text[i];
            if (quote != '\0')
            {
                if (ch == '\\') { i++; continue; }
                if (ch == quote) quote = '\0';
                continue;
            }
            if (ch is '\'' or '"' or '`') { quote = ch; continue; }
            if (ch == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                var newline = text.IndexOf('\n', i);
                if (newline < 0) return -1;
                i = newline;
                continue;
            }
            if (ch == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) return -1;
                i = end + 1;
                continue;
            }
            if (ch == open) depth++;
            else if (ch == close)
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static bool TryReadJsString(string expression, out string value)
    {
        value = "";
        var text = expression.Trim();
        if (text.Length < 2 || text[0] is not ('\'' or '"')) return false;
        var quote = text[0];
        var builder = new StringBuilder();
        var closed = false;
        for (var i = 1; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == quote) { closed = true; break; }
            if (ch != '\\') { builder.Append(ch); continue; }
            if (i + 1 >= text.Length) return false;
            var next = text[++i];
            switch (next)
            {
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case '\\': builder.Append('\\'); break;
                case '\'': builder.Append('\''); break;
                case '"': builder.Append('"'); break;
                case '/': builder.Append('/'); break;
                case 'x' when i + 2 < text.Length &&
                    int.TryParse(text.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex):
                    builder.Append((char)hex);
                    i += 2;
                    break;
                case 'u' when i + 4 < text.Length &&
                    int.TryParse(text.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var unicode):
                    builder.Append((char)unicode);
                    i += 4;
                    break;
                default: builder.Append(next); break;
            }
        }
        if (!closed) return false;
        value = builder.ToString();
        return true;
    }

    private sealed record CacheEntry(DateTimeOffset Expires, ExtractedMedia? Result);

    [GeneratedRegex(@"(?:https?:)?//[A-Za-z0-9._~:/?#@!$&*+,;=%-]+?\.(?:m3u8|mp4)(?:\?[A-Za-z0-9._~:/?#@!$&*+,;=%-]*)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex RawMediaUrl();

    [GeneratedRegex(@"(?:file|src|url|source)\s*[:=]\s*[""'](?<url>(?:https?:)?//[^""'\s<>\\]+?\.(?:m3u8|mp4)(?:\?[^""'\s<>\\]*)?)[""']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex SourceFile();

    [GeneratedRegex(@"MDCore\.wurl\s*=\s*[""'](?<url>[^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex MixdropUrl();
}

/// <summary>Envuelve cada proveedor para anadir las fuentes directas extraidas antes de su reproductor oficial.</summary>
internal sealed class ExtractingMediaSourceProvider(
    IMediaSourceProvider inner, EmbedStreamResolver resolver, ILogger<ExtractingMediaSourceProvider> logger) : IMediaSourceProvider
{
    public string Id => inner.Id;
    public string Name => inner.Name;
    public bool EnabledByDefault => inner.EnabledByDefault;
    public bool SearchesByTitle => inner.SearchesByTitle;
    public bool Supports(string mediaType) => inner.Supports(mediaType);

    public Task<IReadOnlyList<SourceMatch>> SearchAsync(SourceQuery query, CancellationToken ct) =>
        inner.SearchAsync(query, ct);

    public async Task<SourcePlayback> GetPlaybackAsync(SourceMatch match, SourceEpisode? episode, CancellationToken ct)
    {
        var playback = await inner.GetPlaybackAsync(match, episode, ct);
        if (playback.Options.Count == 0 || !playback.Options.Any(EmbedStreamResolver.ShouldAttempt))
            return playback;

        using var extraction = CancellationTokenSource.CreateLinkedTokenSource(ct);
        extraction.CancelAfter(TimeSpan.FromSeconds(3));
        var tasks = playback.Options.Select(async option =>
        {
            if (!EmbedStreamResolver.ShouldAttempt(option)) return new[] { option };
            try
            {
                var extracted = await resolver.ResolveAsync(option.Url!, extraction.Token);
                if (extracted is null) return new[] { option };
                var direct = option with
                {
                    Url = extracted.Url,
                    Mode = PlaybackMode.Direct,
                    Provider = DirectLabel(option.Provider),
                    Sandbox = false,
                    Error = null,
                    Format = extracted.Format,
                    Referer = extracted.NeedsReferer ? option.Url!.AbsoluteUri : null
                };
                return new[] { direct, option };
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new[] { option };
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException or RegexMatchTimeoutException)
            {
                logger.LogDebug("Extraccion fallida para {Host}: {Type}", option.Url?.IdnHost, ex.GetType().Name);
                return new[] { option };
            }
        }).ToArray();

        IReadOnlyList<PlaybackSource>[] groups;
        try { groups = await Task.WhenAll(tasks); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            groups = playback.Options.Select(option => (IReadOnlyList<PlaybackSource>)new[] { option }).ToArray();
        }
        var options = groups.SelectMany(group => group).ToArray();
        return playback with { Options = options };
    }

    private static string DirectLabel(string? provider)
    {
        if (string.IsNullOrWhiteSpace(provider)) return "Video directo";
        return provider.EndsWith(" directo", StringComparison.OrdinalIgnoreCase) ? provider : provider + " directo";
    }
}

internal static class EmbedStreamResolverRegistration
{
    internal static void AddEmbedStreamResolver(this IServiceCollection services)
    {
        services.AddHttpClient<EmbedStreamResolver>(client => client.Timeout = TimeSpan.FromSeconds(6))
            .ConfigurePrimaryHttpMessageHandler(() => CuevanaHttpTransport.CreatePublic(allowRedirect: true));
    }

    internal static void DecorateMediaSourceProviders(this IServiceCollection services)
    {
        var descriptors = services.Where(descriptor => descriptor.ServiceType == typeof(IMediaSourceProvider)).ToArray();
        foreach (var descriptor in descriptors)
        {
            services.Remove(descriptor);
            var captured = descriptor;
            services.Add(new ServiceDescriptor(typeof(IMediaSourceProvider), sp =>
            {
                var inner = captured.ImplementationInstance as IMediaSourceProvider ??
                    (captured.ImplementationFactory is not null
                        ? (IMediaSourceProvider)captured.ImplementationFactory(sp)
                        : (IMediaSourceProvider)ActivatorUtilities.CreateInstance(sp, captured.ImplementationType!));
                return new ExtractingMediaSourceProvider(inner, sp.GetRequiredService<EmbedStreamResolver>(),
                    sp.GetRequiredService<ILogger<ExtractingMediaSourceProvider>>());
            }, captured.Lifetime));
        }
    }
}
