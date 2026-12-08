using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace StreamHub.Services;

internal sealed record LanPairingCode(Uri Address, string Fingerprint, string Credential)
{
    public const int PersonalPort = 5443;
    public const int FriendsPort = 5444;
    public const string PcCookie = "__Host-StreamHub-PC";

    public override string ToString() => $"streamhub-lan:1|{Address.AbsoluteUri}|{Fingerprint}|{Credential}";

    public static bool TryParse(string? input, out LanPairingCode? code)
    {
        code = null;
        if (string.IsNullOrWhiteSpace(input) || input.Length > 256) return false;
        var parts = input.Trim().Split('|');
        if (parts is not ["streamhub-lan:1", var url, var fingerprint, var credential] ||
            Origin(url) is not { } address || !IsHex(fingerprint, 64) ||
            !(IsHex(credential, 64) || (credential.Split('.') is [var id, var key] &&
                Guid.TryParseExact(id, "N", out _) && IsHex(key, 64)))) return false;
        code = new(address, fingerprint.ToLowerInvariant(), credential.ToLowerInvariant());
        return true;
    }

    public static Uri? Origin(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme == "https" &&
        url.Port is PersonalPort or FriendsPort && url.UserInfo.Length == 0 &&
        url.AbsolutePath == "/" && url.Query.Length == 0 && url.Fragment.Length == 0 &&
        IPAddress.TryParse(url.IdnHost, out var address) && IsPrivate(address) ? url : null;

    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var octets = address.GetAddressBytes();
        return octets[0] == 10 || octets is [192, 168, _, _] ||
            (octets[0] == 172 && octets[1] is >= 16 and <= 31);
    }

    public static bool IsHex(string value, int size) => value.Length == size && value.All(Uri.IsHexDigit);

    public static bool Matches(X509Certificate? certificate, string fingerprint)
    {
        if (certificate is null || !IsHex(fingerprint, 64)) return false;
        if (certificate is X509Certificate2 parsed) return MatchesCertificate(parsed, fingerprint);
        using var copy = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        return MatchesCertificate(copy, fingerprint);
    }

    private static bool MatchesCertificate(X509Certificate2 certificate, string fingerprint) =>
        certificate.NotBefore.ToUniversalTime() <= DateTime.UtcNow &&
        certificate.NotAfter.ToUniversalTime() > DateTime.UtcNow &&
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(certificate.RawData), Convert.FromHexString(fingerprint));
}
