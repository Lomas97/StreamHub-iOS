namespace StreamHub.Services;

internal static class DragulaTelegramLink
{
    internal static readonly Uri Web = new("https://web.telegram.org/a/");

    internal static bool IsDragula(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        var normalized = string.Concat(title.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        return normalized is "THEBOULETBROTHERSDRAGULA" or "THEBOULETBROTHERSDRAGULATITANS";
    }
}
