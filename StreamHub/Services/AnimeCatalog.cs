namespace StreamHub.Services;

internal static class AnimeCatalog
{
    internal const int CrunchyrollId = 283;
    internal const string CrunchyrollName = "Crunchyroll";
    internal const string CrunchyrollLogo = "/uFL3c4Cq8M6WoLymlC5Y8bmGytV.png";
    private const string JkAnimeHost = "jkanime.net";
    private const string SearchPrefix = "/buscar/";

    internal static Uri? JkAnimeSearch(string? title, string? language, bool animated)
    {
        if (!animated || !string.Equals(language, "ja", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(title))
            return null;

        var term = title.Trim().Replace('/', ' ').Replace('\\', ' ');
        if (term is "." or ".." || term.Length > 240 || term.Any(char.IsControl)) return null;
        return new Uri($"https://{JkAnimeHost}{SearchPrefix}{Uri.EscapeDataString(term)}/");
    }

    internal static bool IsJkAnimeSearch(Uri url) =>
        url is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Query.Length: 0, Fragment.Length: 0 } &&
        url.IdnHost == JkAnimeHost && url.AbsolutePath.StartsWith(SearchPrefix, StringComparison.Ordinal) &&
        url.AbsolutePath.Length > SearchPrefix.Length + 1 && url.AbsolutePath.EndsWith('/') &&
        url.AbsolutePath[SearchPrefix.Length..^1] is { Length: <= 2880 } term &&
        !Uri.UnescapeDataString(term).Any(c => c is '/' or '\\' || char.IsControl(c));
}
