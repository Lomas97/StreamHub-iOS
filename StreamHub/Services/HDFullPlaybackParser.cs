using StreamHub.Models;

namespace StreamHub.Services;

internal static class HDFullPlaybackParser
{
    private static readonly HashSet<string> VoidTags =
        ["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"];

    internal static IReadOnlyList<HDFullVersion> Parse(string html, Uri page, IReadOnlyDictionary<string, string> providers)
    {
        var frames = new List<Frame>();
        var versions = new List<HDFullVersion>();
        foreach (var (tag, closing, attributes) in HDFullHtml.Elements(html))
        {
            if (closing)
            {
                var index = frames.FindLastIndex(frame => frame.Tag == tag);
                if (index >= 0)
                    CloseThrough(index);
                continue;
            }

            var frame = new Frame(tag, attributes);
            frames.Add(frame);
            var declared = Read(attributes, "data-embed-url", "data-embed");
            var embed = tag == "iframe" ? Read(attributes, "data-src", "src") ?? declared : declared;
            if (tag == "a" && embed is null && Resolve(page, Read(attributes, "href")) is { } link &&
                IsAllowedEmbed(link, providers))
                embed = link.AbsoluteUri;

            if (tag == "iframe" || embed is not null)
            {
                var url = Resolve(page, embed);
                var allowed = url is not null && IsAllowedEmbed(url, providers);
                if (allowed)
                    AddVersion(HDFullVersionKind.Embed, url);
                else if (tag != "iframe" || embed is not null || frames.Any(item => item.IsVersion))
                    AddVersion(HDFullVersionKind.Unavailable, null,
                        url is null ? "La versión no proporciona un enlace HTTPS de inserción válido."
                            : "El proveedor o la ruta de inserción no está autorizado.");
            }
            else if (tag == "video" || tag == "source" && frames.Any(item => item.Tag == "video"))
            {
                var url = Resolve(page, Read(attributes, "src"));
                var type = Read(attributes, "type")?.Split(';')[0].Trim();
                if (url is not null && (type?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true ||
                    string.Equals(type, "application/vnd.apple.mpegurl", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetExtension(url.AbsolutePath).ToLowerInvariant() is ".mp4" or ".webm" or ".ogv" or ".m3u8"))
                    AddVersion(HDFullVersionKind.Direct, url);
            }

            if (VoidTags.Contains(tag))
                CloseThrough(frames.Count - 1);
        }

        CloseThrough(0);
        return versions.Distinct().ToArray();

        string? Metadata(params string[] names) => frames.AsEnumerable().Reverse()
            .Select(frame => Read(frame.Attributes, names)).FirstOrDefault(value => value is not null);

        void AddVersion(HDFullVersionKind kind, Uri? url, string? error = null)
        {
            versions.Add(new(kind, url, url?.Host ?? Metadata("data-provider"),
                Metadata("data-language", "data-lang", "data-langs"),
                Metadata("data-subtitles", "data-subs", "data-subtitle"),
                Metadata("data-quality"), error));
            foreach (var item in frames)
                item.HasVersion = true;
        }

        void CloseThrough(int index)
        {
            for (var position = frames.Count - 1; position >= index; position--)
            {
                var item = frames[position];
                if (item.IsVersion && !item.HasVersion)
                    AddVersion(HDFullVersionKind.Unavailable, null, "La versión no proporciona un enlace de reproducción.");
                frames.RemoveAt(position);
            }
        }
    }

    internal static bool IsAllowedEmbed(Uri url, IReadOnlyDictionary<string, string> providers) =>
        HDFullDomainProvider.IsHttps(url) &&
        (url.IdnHost != "powwideo.org" || EmbedDiagnostics.IsPowvideoEmbed(url)) &&
        (url.IdnHost != "hqq.tv" || NativePageAddresses.IsHDFullPlayer(url)) &&
        providers.Any(provider => provider.Key.Equals(url.IdnHost, StringComparison.OrdinalIgnoreCase) &&
            provider.Value.StartsWith('/') && provider.Value.Length > 1 &&
            url.AbsolutePath.StartsWith(provider.Value, StringComparison.Ordinal));

    internal static Uri? Resolve(Uri page, string? value) =>
        !string.IsNullOrWhiteSpace(value) && Uri.TryCreate(page, value, out var url) &&
        HDFullDomainProvider.IsHttps(url) ? url : null;

    private static string? Read(IReadOnlyDictionary<string, string> attributes, params string[] names) =>
        names.Select(name => attributes.GetValueOrDefault(name)?.Trim())
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private sealed class Frame(string tag, Dictionary<string, string> attributes)
    {
        public string Tag { get; } = tag;
        public Dictionary<string, string> Attributes { get; } = attributes;
        public bool IsVersion => Attributes.ContainsKey("data-provider") ||
            Attributes.ContainsKey("data-quality") && Read(Attributes, "data-language", "data-lang", "data-langs") is not null;
        public bool HasVersion { get; set; }
    }
}
