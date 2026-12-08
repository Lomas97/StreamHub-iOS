using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;

namespace StreamHub.Services;

internal enum OscarAnnouncement { Scheduled, Pending, Published, Unavailable }

internal sealed class OscarSeasonStatus(HttpClient http, IMemoryCache cache, ILogger<OscarSeasonStatus> logger)
{
    internal const int Year = 2027;
    internal const string CeremonyUrl = "https://www.oscars.org/oscars/ceremonies/2027";
    internal static readonly DateOnly AnnouncementDate = new(2027, 1, 21);

    internal async Task<OscarAnnouncement> GetAsync(CancellationToken ct)
    {
        if (DateOnly.FromDateTime(DateTime.UtcNow) < AnnouncementDate) return OscarAnnouncement.Scheduled;
        return await cache.GetOrCreateAsync("oscar-announcement:2027", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
            try
            {
                var html = await http.GetStringAsync(CeremonyUrl, ct);
                return HasNominationEntries(html) ? OscarAnnouncement.Published : OscarAnnouncement.Pending;
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "No se pudo consultar el anuncio de los Oscar de {Year}.", Year);
                return OscarAnnouncement.Unavailable;
            }
        });
    }

    internal static bool HasNominationEntries(string html)
    {
        var withoutScripts = Regex.Replace(html, @"<(script|style)\b[^>]*>.*?</\1\s*>", " ",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var text = WebUtility.HtmlDecode(Regex.Replace(withoutScripts, @"<[^>]*>", " "));
        var marker = Regex.Match(text, @"\bWinners\s*&\s*Nominees\b", RegexOptions.IgnoreCase);
        if (!marker.Success) return false;
        var entries = text[(marker.Index + marker.Length)..];
        return Regex.IsMatch(entries, @"\bBest\s+Picture\b", RegexOptions.IgnoreCase) &&
            Regex.Matches(entries, @"\bNominees\s+\S", RegexOptions.IgnoreCase).Count >= 5;
    }
}
