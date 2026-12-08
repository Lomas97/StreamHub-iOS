using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace StreamHub.Services;

/// <summary>Interpreta los enlaces del intermediario de Cuevana sin solicitar ni ejecutar su JavaScript.</summary>
public sealed class CuevanaLinkResolver
{
    internal const string HyperHost = "lkhjerbhye3wikhoduh5xiczuvd.lol";
    internal static bool IsMultilingualHost(Uri player) =>
        player.IdnHost is "vsembed.ru" or "vidlink.pro" or "player.videasy.net" or "vidapi.xyz";
    internal static bool SupportsVerifiedUnsandboxedEmbed(Uri player) =>
        player.IsAbsoluteUri && player.IdnHost is (HyperHost or "vsembed.ru" or "vidapi.xyz") &&
        IsAllowedPlayer(player);
    private const string GatewayHost = "tungtungsahur.cuevana3t.pro";
    // Constante del formato publicada en el documento intermedio, sin datos de sesión.
    private const string DecoderKey = "a45f04ce-2394-47c3-b718-0ecd97ce51d6";
    private const int MaxEncodedLength = 2048;

    private static readonly IReadOnlyDictionary<char, Uri> Providers = new Dictionary<char, Uri>
    {
        ['1'] = new($"https://{HyperHost}/v/"),
        ['2'] = new("https://filemoon.sx/e/"),
        ['3'] = new("https://vibuxer.com/e/"),
        ['4'] = new("https://dood.li/e/")
    };

    private static readonly Regex VideoId = new(@"\A[A-Za-z0-9_-]{1,256}\z", RegexOptions.CultureInvariant);

    public Uri? Resolve(Uri gateway)
    {
        if (!IsHttps(gateway) || gateway.IdnHost != GatewayHost || gateway.AbsolutePath != "/" ||
            gateway.Fragment.Length != 0 || gateway.Query.Length > MaxEncodedLength * 3 + 16)
            return null;

        var query = QueryHelpers.ParseQuery(gateway.Query);
        if (query.TryGetValue("token", out var token))
            return token.Count == 1 ? ResolveToken(token[0]) : null;

        if (!query.TryGetValue("v", out var encoded) || encoded.Count != 1 ||
            Decode(encoded[0]) is not { } buffer || buffer.Any(value => value > 127) ||
            !Uri.TryCreate(Encoding.ASCII.GetString(buffer), UriKind.Absolute, out var player))
            return null;

        return IsAllowedPlayer(player) ? player : null;
    }

    private static Uri? ResolveToken(string? token)
    {
        if (token is not { Length: > 1 and <= MaxEncodedLength } ||
            !Providers.TryGetValue(token[0], out var provider) ||
            Decode(token[1..]) is not { } buffer)
            return null;

        for (var index = 0; index < buffer.Length; index++)
            buffer[index] ^= (byte)DecoderKey[index % DecoderKey.Length];

        if (buffer.Any(value => value > 127))
            return null;

        var id = Encoding.ASCII.GetString(buffer);
        return VideoId.IsMatch(id) ? new Uri(provider, id) : null;
    }

    private static byte[]? Decode(string? value)
    {
        if (value is not { Length: > 0 and <= MaxEncodedLength })
            return null;

        var encoded = string.Concat(value.Where(character => character is not ('\t' or '\n' or '\f' or '\r' or ' ')));
        // atob acepta Base64 sin relleno cuando faltan uno o dos signos '='.
        encoded = (encoded.Length % 4) switch
        {
            2 => encoded + "==",
            3 => encoded + "=",
            _ => encoded
        };
        var buffer = new byte[encoded.Length];
        return Convert.TryFromBase64String(encoded, buffer, out var count) && count > 0 ? buffer[..count] : null;
    }

    internal static bool TryPlayer(string? value, out Uri? player)
    {
        player = null;
        if (value is not { Length: > 0 and <= MaxEncodedLength } ||
            !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var candidate) ||
            !IsAllowedPlayer(candidate))
            return false;

        player = candidate;
        return true;
    }

    internal static string PlayerName(Uri player) => player.IdnHost switch
    {
        HyperHost => "Hyper",
        "filemoon.sx" => "Filemoon",
        "vibuxer.com" => "Nebula",
        "dood.li" => "Eclipse",
        "vsembed.ru" => "Goldmember",
        "vidlink.pro" => "Death Star",
        "player.videasy.net" => "Trinity",
        "vidapi.xyz" => "Mahoutokoro",
        _ => player.IdnHost
    };

    private static bool IsAllowedPlayer(Uri player) =>
        IsHttps(player) && player.Fragment.Length == 0 &&
        (IsMultilingualPlayer(player) || player.Query.Length == 0 &&
        Providers.Values.Any(provider => player.IdnHost == provider.IdnHost &&
            player.AbsolutePath.StartsWith(provider.AbsolutePath, StringComparison.Ordinal) &&
            VideoId.IsMatch(player.AbsolutePath[provider.AbsolutePath.Length..])));

    private static bool IsMultilingualPlayer(Uri player)
    {
        var query = QueryHelpers.ParseQuery(player.Query);
        const string mediaPath = @"/(?:movie/[0-9]+|tv/[0-9]+/[0-9]+/[0-9]+)\z";
        return player.IdnHost switch
        {
            "vsembed.ru" => player.AbsolutePath is "/embed/movie" or "/embed/tv" &&
                query.TryGetValue("tmdb", out var id) && id.Count == 1 && int.TryParse(id[0], out var number) && number > 0 &&
                query.All(pair => pair.Value.Count == 1 && pair.Key is "tmdb" or "season" or "episode" or "ds_lang"),
            "vidlink.pro" => Regex.IsMatch(player.AbsolutePath, @"\A" + mediaPath) &&
                query.All(pair => pair.Value.Count == 1 && pair.Key is "sub_label" or "primaryColor" or
                    "secondaryColor" or "iconColor" or "icons" or "player" or "title" or "poster" or "autoplay"),
            "player.videasy.net" => query.Count == 0 && Regex.IsMatch(player.AbsolutePath, @"\A" + mediaPath),
            "vidapi.xyz" => query.Count == 0 && Regex.IsMatch(player.AbsolutePath, @"\A/embed" + mediaPath),
            _ => false
        };
    }

    private static bool IsHttps(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0;
}
