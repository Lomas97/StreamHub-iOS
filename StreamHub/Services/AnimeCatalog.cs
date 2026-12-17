namespace StreamHub.Services;

internal static class AnimeCatalog
{
    internal const int CrunchyrollId = 283;
    internal const string CrunchyrollName = "Crunchyroll";
    internal const string CrunchyrollLogo = "/uFL3c4Cq8M6WoLymlC5Y8bmGytV.png";
    internal const string JkAnimeId = "jkanime";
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

    internal static bool IsJkAnimePage(Uri url) =>
        url is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0 } &&
        (url.Query.Length == 0 || System.Text.RegularExpressions.Regex.IsMatch(url.Query, @"\A\?servidor=[0-9]{1,2}\z")) &&
        url.IdnHost == JkAnimeHost &&
        System.Text.RegularExpressions.Regex.IsMatch(url.AbsolutePath, @"\A/[a-z0-9][a-z0-9-]{0,180}/(?:[1-9][0-9]{0,4}/)?\z") &&
        url.AbsolutePath is not ("/buscar/" or "/directorio/" or "/login/" or "/registro/");

    /// <summary>Servidor del episodio: JKAnime lo elige en la página; StreamHub lo indica con ?servidor=N.</summary>
    internal static Uri JkAnimeServer(Uri episode, int index) =>
        new(episode.GetLeftPart(UriPartial.Path) + FormattableString.Invariant($"?servidor={index}"));

    internal static bool IsJkAnimeEpisode(Uri url, int number) =>
        IsJkAnimePage(url) && url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries) is [_, var episode] &&
        int.TryParse(episode, out var value) && value == number;

}
