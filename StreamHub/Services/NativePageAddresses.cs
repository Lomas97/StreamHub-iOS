using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace StreamHub.Services;

internal static class NativePageAddresses
{
    internal static bool IsHDFullPlayer(Uri uri) =>
        uri is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0 } &&
        (uri.IdnHost switch
        {
            "hqq.tv" => uri.AbsolutePath == "/player/embed_player.php" &&
                Regex.IsMatch(uri.Query, @"\A\?vid=[A-Za-z0-9_-]{1,256}&autoplay=no\z"),
            "vidmoly.biz" or "powwideo.org" or "powvideo.org" or "streamplay.to" =>
                uri.Query.Length == 0 && Regex.IsMatch(uri.AbsolutePath, @"\A/embed-[A-Za-z0-9_-]{1,275}\.html\z"),
            "mixdrop.bz" or "streamtape.com" =>
                uri.Query.Length == 0 && Regex.IsMatch(uri.AbsolutePath, @"\A/e/[A-Za-z0-9_-]{1,256}\z"),
            _ => false
        });

    internal const string VivariumId = "vivarium-pagina";
    internal const string CuevanaId = "cuevana-pagina";
    internal const string CuevanaHost = "cuevana3q.pro";

    internal static Uri? Vivarium(int id, string? title, string? originalTitle, int? season, int? episode)
    {
        var slug = season is not null && id == 214582 ? "the-devils-plan" : Slug(originalTitle);
        if (slug.Length == 0) slug = Slug(title);
        if (id <= 0 || slug.Length == 0) return null;
        if (season is null && episode is null)
            return new(FormattableString.Invariant($"https://vivarium.st/m/{slug}-{id}?w=1"));
        return season is >= 0 && episode is > 0
            ? new Uri(FormattableString.Invariant($"https://vivarium.st/s/{slug}-{id}?w=1&s={season}&e={episode}")) : null;
    }

    internal static bool IsCuevana(Uri uri) => uri.Scheme == "https" && uri.IdnHost == CuevanaHost &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0;

    private static string Slug(string? title)
    {
        if (title is not { Length: > 0 and <= 300 }) return "";
        var letters = string.Concat(title.Normalize(NormalizationForm.FormD)
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark));
        return Regex.Replace(letters.ToLowerInvariant().Replace("'", "").Replace("’", ""), "[^a-z0-9]+", "-").Trim('-');
    }
}
