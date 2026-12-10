using System.Text;
using System.Text.RegularExpressions;

namespace StreamHub.Services;

internal static class CuevanaPageMetadata
{
    private static readonly Regex MovieTitle = new(
        @"^Película\s+(?<title>.+?)\s+Gratis Online\s+\((?<year>\d{4})\)$", RegexOptions.IgnoreCase);

    internal static string Title(string html) => HDFullHtml.Tags(HDFullHtml.VisibleMarkup(html), "meta")
        .FirstOrDefault(tag => tag.GetValueOrDefault("property") == "og:title")?.GetValueOrDefault("content") ?? "";

    internal static bool MatchesMovie(string html, IEnumerable<string> titles, string year)
    {
        var match = MovieTitle.Match(Title(html));
        return match.Success && match.Groups["year"].Value == year &&
            titles.Any(value => Normalize(value) == Normalize(match.Groups["title"].Value));
    }

    internal static bool MatchesEpisode(string html, string title, SourceEpisode episode)
    {
        var match = Regex.Match(Title(html), @"^Episodio\s+(?<season>\d+)x(?<number>\d+)\s+“(?<title>[^”]+)”",
            RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups["season"].Value, out var season) && season == episode.Season &&
            int.TryParse(match.Groups["number"].Value, out var number) && number == episode.Number &&
            Normalize(match.Groups["title"].Value) == Normalize(title);
    }

    internal static string Normalize(string value) => string.Concat(value.Normalize(NormalizationForm.FormD)
        .Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));
}

internal sealed class CuevanaRequestException(string message, System.Net.HttpStatusCode? statusCode = null) : Exception(message)
{
    internal System.Net.HttpStatusCode? StatusCode { get; } = statusCode;
}
