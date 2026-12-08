namespace StreamHub.Services;

public static class UpdateDownloadLink
{
    public static bool IsAllowed(Uri? uri)
    {
        if (uri is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 } ||
            uri.IdnHost != "drive.google.com" || uri.Fragment.Length != 0 || uri.OriginalString.Length > 2048) return false;
        var segments = uri.AbsolutePath.Split('/');
        return segments is ["", "file", "d", var file, "view"] &&
            ValidIdentifier(file, 200) && ValidResourceKey(uri.Query);
    }

    private static bool ValidResourceKey(string query)
    {
        if (query.Length == 0) return true;
        var found = false;
        foreach (var parameter in query[1..].Split('&'))
        {
            var pair = parameter.Split('=', 2);
            if (Uri.UnescapeDataString(pair[0]) != "resourcekey") continue;
            if (found || pair.Length != 2 || !ValidIdentifier(Uri.UnescapeDataString(pair[1]), 250)) return false;
            found = true;
        }
        return true;
    }

    private static bool ValidIdentifier(string value, int limit) =>
        value.Length > 0 && value.Length <= limit &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}
