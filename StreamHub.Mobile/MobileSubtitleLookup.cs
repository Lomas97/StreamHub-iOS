using System.Text.Json;
using StreamHub.Services;

namespace StreamHub.Mobile;

internal static class MobileSubtitleLookup
{
    internal static async Task<(IReadOnlyList<SubtitleCue> Cues, bool PrimaryFailed)> FindAsync(
        Func<CancellationToken, Task<IReadOnlyList<SubtitleCue>>> primary,
        Func<CancellationToken, Task<IReadOnlyList<SubtitleCue>>> alternative, CancellationToken ct)
    {
        IReadOnlyList<SubtitleCue> found = [];
        var primaryFailed = false;
        try { found = await primary(ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is
            (IOException or HttpRequestException or JsonException or InvalidDataException or OperationCanceledException))
        {
            primaryFailed = true;
        }
        ct.ThrowIfCancellationRequested();
        if (found.Count == 0) found = await alternative(ct);
        ct.ThrowIfCancellationRequested();
        return (found, primaryFailed);
    }
}
