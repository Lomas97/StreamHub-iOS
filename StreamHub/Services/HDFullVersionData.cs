using System.Text.Json;
using System.Text.RegularExpressions;
using StreamHub.Models;

namespace StreamHub.Services;

internal sealed class HDFullVersionData
{
    private static readonly Regex Scripts = new(@"<script\b(?<attrs>[^>]*)>(?<body>.*?)</script\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex ProviderCode = new(@"\A[A-Za-z0-9_-]{1,256}\z", RegexOptions.CultureInvariant);

    // Plantillas verificadas en el catálogo JavaScript de la ficha autenticada.
    private static readonly Dictionary<string, string> InlineTemplates = new(StringComparer.Ordinal)
    {
        ["2"] = "https://streamplay.to/embed-%s-920x560.html",
        ["6"] = "https://streamtape.com/e/%s",
        ["15"] = "https://mixdrop.bz/e/%s",
        ["45"] = "https://hqq.tv/player/embed_player.php?vid=%s&autoplay=no",
        ["40"] = "https://vidmoly.biz/embed-%s-920x560.html"
    };
    private static readonly Regex SportsFlag = new(
        @"\bhayFutbol\s*=\s*(?<value>0|1|false|true)\s*;", RegexOptions.CultureInvariant);

    private static readonly Regex InlineAd = new(
        """(?:\A|[;\r\n])\s*var\s+ad\s*=\s*(?:"(?<payload>(?:\\.|[^"\\\r\n])*)"|'(?<payload>(?:\\.|[^'\\\r\n])*)')\s*(?=;|[\r\n]|\z)""",
        RegexOptions.CultureInvariant | RegexOptions.Singleline,
        TimeSpan.FromMilliseconds(250));

    internal static HDFullVersionData Read(string body, string? mediaType)
    {
        var result = new HDFullVersionData();
        Group? inlineAd = null;
        string? sportsFlag = null;
        foreach (Match script in Scripts.Matches(body))
        {
            var attributes = HDFullHtml.Tags($"<script {script.Groups["attrs"].Value}>", "script").FirstOrDefault();
            var src = attributes?.GetValueOrDefault("src") ?? "";
            var scriptPath = src.Split('?', '#')[0];
            result.ProviderScript |= scriptPath.EndsWith("/js/providers.js", StringComparison.OrdinalIgnoreCase) ||
                scriptPath.Equals("js/providers.js", StringComparison.OrdinalIgnoreCase);
            result.WatchScript |= scriptPath.Split('/').Last().Equals("watch.js", StringComparison.OrdinalIgnoreCase);
            if (src.Length == 0 && result.InlineAdLength == 0 &&
                InlineAd.Match(script.Groups["body"].Value) is { Success: true } ad)
            {
                inlineAd = ad.Groups["payload"];
                result.InlineAdLength = inlineAd.Length;
            }
            if (src.Length == 0 && sportsFlag is null &&
                SportsFlag.Match(script.Groups["body"].Value) is { Success: true } flag)
                sportsFlag = flag.Groups["value"].Value;
            if (src.Length == 0 && script.Groups["body"].Length > 0)
                result.InlineScripts++;
            result.ViewScript |= src.Contains("jquery.hdfull.view", StringComparison.OrdinalIgnoreCase);
            if (attributes?.GetValueOrDefault("type")?.Split(';')[0].Trim()
                    .Equals("application/json", StringComparison.OrdinalIgnoreCase) != true)
                continue;
            result.JsonScripts++;
            result.ReadJson(script.Groups["body"].Value);
        }
        if (mediaType?.EndsWith("/json", StringComparison.OrdinalIgnoreCase) == true ||
            mediaType?.EndsWith("+json", StringComparison.OrdinalIgnoreCase) == true)
            result.ReadJson(body);
        if (inlineAd is { Length: > 0 } && result.ProviderScript && result.ViewScript)
            result.ReadInlineVersions(inlineAd.Value, sportsFlag);
        return result;
    }

    private readonly List<VersionRow> rows = [];
    private readonly Dictionary<string, string> templates = new(StringComparer.Ordinal);
    internal bool InlineAdDecoded { get; private set; }
    internal int InlineAdLength { get; private set; }
    internal bool WatchScript { get; private set; }
    internal int InlineScripts { get; private set; }
    internal int JsonScripts { get; private set; }
    internal int MalformedJson { get; private set; }
    internal int RowCount => rows.Count;
    internal int RowsWithUrl => rows.Count(row => row.Url is not null);
    internal int RowsWithCode => rows.Count(row => row.Code is not null);
    internal int RowsWithoutAddress => rows.Count(row => row.Url is null && row.Code is null);
    internal int TemplateCount => templates.Count;
    internal bool ProviderScript { get; private set; }
    internal bool ViewScript { get; private set; }
    internal bool NeedsTemplates => !InlineAdDecoded && rows.Any(row => row.Url is null && row.Code is not null &&
        !templates.ContainsKey(row.Provider));

    private void ReadInlineVersions(string payload, string? sportsFlag)
    {
        if (payload.Length > 1024 * 1024)
            return;

        try
        {
            var bytes = Convert.FromBase64String(payload);
            if (bytes.Any(value => value >= 126))
                return;

            // La vista aplica atob(links).substrings(14), con retorno por 126 para caracteres negativos.
            var decoded = new string(bytes.Select(value => (char)((value + 112) % 126)).ToArray());
            using var document = JsonDocument.Parse(decoded);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return;

            InlineAdDecoded = true;
            foreach (var pair in InlineTemplates)
                templates.TryAdd(pair.Key, pair.Value);
            if (sportsFlag is "0" or "false")
                templates.TryAdd("1", "https://powvideo.org/embed-%s-920x560.html");
            else if (sportsFlag is "1" or "true")
                templates.TryAdd("1", "https://powwideo.org/embed-%s-920x560.html");

            Visit(document.RootElement);
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            MalformedJson++;
        }
    }

    internal void ReadJson(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            Visit(document.RootElement);
        }
        catch (JsonException)
        {
            MalformedJson++;
        }
    }

    internal IEnumerable<HDFullVersion> Resolve(Uri page, IReadOnlyDictionary<string, string> allowed)
    {
        foreach (var row in rows.Distinct())
        {
            var value = row.Url;
            string? failure = null;
            if (value is null)
            {
                if (row.Code is null || !ProviderCode.IsMatch(row.Code))
                    failure = "La versión no aporta una URL o un código de proveedor utilizable.";
                else if (templates.TryGetValue(row.Provider, out var template))
                    value = template.Replace("%s", row.Code, StringComparison.Ordinal);
                else
                    failure = "La versión tiene un código, pero falta la plantilla de inserción de su proveedor.";
            }

            var url = NativePageAddresses.ReachableHDFullPlayer(HDFullPlaybackParser.Resolve(page, value));
            if (url is not null && HDFullPlaybackParser.IsAllowedEmbed(url, allowed))
                yield return new(HDFullVersionKind.Embed, url, url.Host, row.Language, row.Subtitles, row.Quality);
            else
                yield return new(HDFullVersionKind.Unavailable, null, row.Provider, row.Language, row.Subtitles, row.Quality,
                    failure ?? "La URL de inserción o su proveedor no está autorizado.");
        }
    }

    private void Visit(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in node.EnumerateArray())
                Visit(element);
        }
        else if (node.ValueKind == JsonValueKind.Object)
        {
            var provider = Value(node, "provider");
            var code = Value(node, "code");
            var language = Value(node, "lang");
            var quality = Value(node, "quality");
            var url = Value(node, "embedUrl") ?? Value(node, "embed") ?? Value(node, "url");
            if (provider is not null && (code is not null || url is not null || language is not null || quality is not null))
            {
                var subtitles = Value(node, "subtitles") ?? Value(node, "subs");
                (language, subtitles) = language switch
                {
                    "ESP" => ("Español", subtitles),
                    "LAT" => ("Español latino", subtitles),
                    "ENG" => ("Inglés", subtitles),
                    "ESPSUB" => (null, subtitles ?? "Español"),
                    _ => (language, subtitles)
                };
                rows.Add(new(provider, code, url, language, subtitles, quality));
            }

            foreach (var field in node.EnumerateObject())
            {
                if (field.Value.ValueKind == JsonValueKind.Object && Value(field.Value, "t") == "s" &&
                    Value(field.Value, "d") is { } template && template.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                    template.IndexOf("%s", StringComparison.Ordinal) is var slot && slot >= 0 &&
                    slot == template.LastIndexOf("%s", StringComparison.Ordinal) &&
                    Uri.TryCreate(template.Replace("%s", "placeholder", StringComparison.Ordinal), UriKind.Absolute, out _))
                    templates.TryAdd(field.Name, template);
                Visit(field.Value);
            }
        }
    }

    private static string? Value(JsonElement node, string name)
    {
        if (!node.TryGetProperty(name, out var value))
            return null;
        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private sealed record VersionRow(string Provider, string? Code, string? Url,
        string? Language, string? Subtitles, string? Quality);
}
