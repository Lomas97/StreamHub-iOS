namespace StreamHub.Services;

public sealed record PlaybackSegment(string Kind, double Start, double End)
{
    public static bool IsValid(PlaybackSegment? segment) => segment is not null &&
        segment.Kind is "intro" or "recap" or "credits" && double.IsFinite(segment.Start) &&
        double.IsFinite(segment.End) && segment.Start >= 0 && segment.End > segment.Start && segment.End <= 86_400;
}
