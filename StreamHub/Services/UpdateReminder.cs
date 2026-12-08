using System.Globalization;

namespace StreamHub.Services;

public static class UpdateReminder
{
    public static string Defer(UpdateRelease update, DateTimeOffset now) =>
        FormattableString.Invariant($"{update.Version}:{update.Build}:{update.Sha256}|{now.AddDays(1).ToUnixTimeSeconds()}");

    public static bool IsDeferred(string? reminder, UpdateRelease update, DateTimeOffset now) =>
        reminder?.Split('|') is [var key, var until] &&
        key.Split(':') is [var versionText, var buildText, var hash] &&
        Version.TryParse(versionText, out var savedVersion) && Version.TryParse(update.Version, out var version) &&
        UpdateService.Comparable(savedVersion) == UpdateService.Comparable(version) &&
        long.TryParse(buildText, NumberStyles.None, CultureInfo.InvariantCulture, out var build) && build == update.Build &&
        string.Equals(hash, update.Sha256, StringComparison.OrdinalIgnoreCase) &&
        long.TryParse(until, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) &&
        seconds > now.ToUnixTimeSeconds();
}
