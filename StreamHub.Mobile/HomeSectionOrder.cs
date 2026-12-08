using System.Text.Json;
using StreamHub.Services;

namespace StreamHub.Mobile;

internal static class HomeSectionOrder
{
    private static readonly (string Id, bool Adjustable)[] Layout =
    [
        ("week", true), ("continue", true), ("watchlist", true), ("personal", true),
        ("trending", false), ("top", true), ("newmovies", true), ("newtv", true)
    ];

    internal static SyncHomeSection[] Read(IEnumerable<JsonElement>? saved)
    {
        if (saved is null) return [];
        var result = new List<SyncHomeSection>();
        foreach (var section in saved)
        {
            if (section.ValueKind != JsonValueKind.Object || !section.TryGetProperty("id", out var id) ||
                id.ValueKind != JsonValueKind.String || id.GetString() is not { } key) continue;
            var visible = !section.TryGetProperty("visible", out var value) || value.ValueKind != JsonValueKind.False;
            result.Add(new(key, visible));
        }
        return [.. result.DistinctBy(section => section.Id)];
    }

    internal static IEnumerable<string> Visible(IEnumerable<JsonElement>? saved)
    {
        var adjustable = Layout.Where(section => section.Adjustable).Select(section => section.Id).ToArray();
        var ordered = new Queue<SyncHomeSection>(Read(saved).Where(section => adjustable.Contains(section.Id))
            .Concat(adjustable.Select(id => new SyncHomeSection(id, true))).DistinctBy(section => section.Id));
        foreach (var section in Layout)
        {
            var current = section.Adjustable ? ordered.Dequeue() : new SyncHomeSection(section.Id, true);
            if (current.Visible) yield return current.Id;
        }
    }
}
