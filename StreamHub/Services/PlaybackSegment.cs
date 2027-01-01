namespace StreamHub.Services;

public sealed record PlaybackCheckpoint(double Seconds, double Duration, bool Ended, double Effective);

internal static class PlaybackCompletion
{
    internal static bool Reached(double? seconds, double? duration, IEnumerable<PlaybackSegment> segments)
    {
        if (seconds is not { } position || duration is not { } length ||
            !double.IsFinite(position) || !double.IsFinite(length) ||
            length <= 0 || position <= 0 || position > length + 2) return false;

        if (position >= length - Math.Min(15, length * .025)) return true;

        // Desde el 90 % cuenta como visto. Los vídeos de menos de cinco minutos suelen ser anuncios o avances.
        if (length >= 300 && position >= length * .9) return true;

        // Only use credits that align with the end of the current cut.
        var tolerance = Math.Min(60, Math.Max(12, length * .025));
        return segments.Any(segment => segment.Kind == "credits" && PlaybackSegment.IsValid(segment) &&
            segment.Start >= length * .8 && Math.Abs(segment.End - length) <= tolerance &&
            position >= segment.Start);
    }
}

public sealed record PlaybackSegment(string Kind, double Start, double End)
{
    public static bool IsValid(PlaybackSegment? segment) => segment is not null &&
        segment.Kind is "intro" or "recap" or "credits" && double.IsFinite(segment.Start) &&
        double.IsFinite(segment.End) && segment.Start >= 0 && segment.End > segment.Start && segment.End <= 86_400;
}
