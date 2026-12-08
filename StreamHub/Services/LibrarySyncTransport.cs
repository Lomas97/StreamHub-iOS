using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace StreamHub.Services;

internal sealed class LibrarySyncTransport
{
    internal static HttpClient Create(string fingerprint, TimeSpan timeout) =>
        new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            SslOptions = new() { RemoteCertificateValidationCallback = (_, cert, _, _) => LanPairingCode.Matches(cert, fingerprint) }
        }) { Timeout = timeout, MaxResponseContentBufferSize = 8 * 1024 * 1024 };

    internal static HttpRequestMessage Request(Uri address, string profile, string token, LibrarySyncRequest changes)
    {
        if (LanPairingCode.Origin(address.AbsoluteUri) is null || !Guid.TryParseExact(profile, "N", out _) ||
            !LanPairingCode.IsHex(token, 64)) throw new InvalidOperationException("Vínculo de biblioteca inválido.");
        var message = new HttpRequestMessage(HttpMethod.Post, new Uri(address, $"api/library-sync/{profile}"));
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        message.Content = JsonContent.Create(changes);
        return message;
    }

    internal static bool ValidSnapshot(LibrarySyncSnapshot? snapshot, string expectedProfile) =>
        snapshot is { List.Length: <= 12000, Progress.Length: <= 12000 } &&
        snapshot.Profile == expectedProfile &&
        (snapshot.ProfileDetails is null || snapshot.ProfileDetails.Valid) &&
        (snapshot.Experience is null || snapshot.Experience.Valid) &&
        LibrarySyncRules.ValidSessions(snapshot.Sessions) && LibrarySyncRules.ValidFollows(snapshot.SeriesFollows) &&
        (snapshot.SessionPage is null || snapshot.Sessions is { Length: <= LibrarySyncRules.SessionPageSize } &&
            snapshot.SessionPage.Acknowledged is { Length: <= LibrarySyncRules.SessionPageSize } &&
            LibrarySyncRules.ValidSessions(snapshot.SessionPage.Acknowledged) &&
            SyncSessionCursor.ValidId(snapshot.SessionPage.NextAfter) &&
            (snapshot.SessionPage.NextAfter is null || snapshot.Sessions.All(item =>
                string.CompareOrdinal(item.Id, snapshot.SessionPage.NextAfter) <= 0))) &&
        (snapshot.Avatar is null || snapshot.Avatar.Valid) &&
        (snapshot.ConfirmedAvatarDigest is null ||
            snapshot.Avatar is null && SyncAvatarChange.IsDigest(snapshot.ConfirmedAvatarDigest)) &&
        (snapshot.PreferredLanguage is null || PlaybackLanguage.IsPreference(snapshot.PreferredLanguage)) &&
        (snapshot.Collections is null || snapshot.Collections.Length <= 2000 &&
            snapshot.Collections.All(item => item is { Valid: true }) &&
            snapshot.Collections.Select(item => item.Id).Distinct().Count() == snapshot.Collections.Length) &&
        (snapshot.Favorites is null || snapshot.Favorites.Length <= 12000 &&
            snapshot.Favorites.All(title => title is { Valid: true }) &&
            snapshot.Favorites.Distinct().Count() == snapshot.Favorites.Length) &&
        snapshot.List.All(title => title is { Valid: true }) &&
        snapshot.Progress.All(position => position is { Valid: true }) &&
        snapshot.List.Distinct().Count() == snapshot.List.Length &&
        snapshot.Progress.Select(position => position.Key).Distinct().Count() == snapshot.Progress.Length;
}
