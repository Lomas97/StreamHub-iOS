using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace StreamHub.Services;

internal static class VivariumProbe
{
    internal static Uri? ParseEpisodePage(string? value)
    {
        if (value is not { Length: > 0 and <= 1024 } ||
            !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var url) ||
            url.Scheme != Uri.UriSchemeHttps || url.IdnHost is not ("vivarium.st" or "vivarium.su") ||
            !url.IsDefaultPort || url.UserInfo.Length > 0 || url.Fragment.Length > 0 ||
            !Regex.IsMatch(url.AbsolutePath, @"\A/s/[a-z0-9-]+-[1-9][0-9]*/?\z"))
            return null;

        var query = QueryHelpers.ParseQuery(url.Query);
        return query.Count == 3 && query.TryGetValue("w", out var watch) && watch.Count == 1 && watch[0] == "1" &&
            PositiveNumber("s") && PositiveNumber("e") ? url : null;

        bool PositiveNumber(string key) => query.TryGetValue(key, out var values) && values.Count == 1 &&
            int.TryParse(values[0], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var number) && number > 0;
    }
}
