using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace StreamHub.Mobile;

// Widget «Continuar viendo»: publica lo que tienes a medias y abre el título que se toque en el widget.
public sealed partial class Main
{
    [Inject] private IServiceProvider Provider { get; set; } = default!;
    private string? widgetSignature;
    private bool homeLaunchHooked;

    private void HookHomeLaunch()
    {
        if (homeLaunchHooked) return;
        homeLaunchHooked = true;
        HomeLaunch.Requested += OnHomeLaunchRequested;
    }

    private void UnhookHomeLaunch() => HomeLaunch.Requested -= OnHomeLaunchRequested;

    private void OnHomeLaunchRequested() => _ = InvokeAsync(StateHasChanged);

    private async Task HomeWidgetAfterRenderAsync()
    {
        HookHomeLaunch();
        if (importRequired || (!State.Exists && !HomeLaunch.AutoPlay)) return;
        if (State.Exists) PublishHomeWidget();
        if (HomeLaunch.Take() is not { } key) return;
        var parts = key.Split(':');
        if (parts.Length < 2 || parts[0] is not ("movie" or "tv") || !int.TryParse(parts[1], out var id)) return;
        int? season = parts.Length > 2 && int.TryParse(parts[2], out var s) && s >= 0 ? s : null;
        int? episode = parts.Length > 3 && int.TryParse(parts[3], out var e) && e > 0 ? e : null;
        var title = State.Recent.FirstOrDefault(item => item.Title.Type == parts[0] && item.Title.Id == id)?.Title
            ?? new LocalTitle(parts[0], id, "", null);
        try
        {
            await OpenAsync(title, season, episode);
            // StreamHub TV: lo que se lanza desde el móvil empieza a reproducirse solo (como en el PC).
            if ((Tv || HomeLaunch.AutoPlay) && parts[^1] == "play" && detail is not null) await PlayAsync();
        }
        catch (InvalidOperationException) { }
    }

    private void PublishHomeWidget()
    {
        if (Provider.GetService<IHomeWidget>() is not { } widget) return;
        var items = Continuing.Take(4).Select(item => new HomeWidgetItem(
            item.Title.Type == "tv" && item.Season is { } season && item.Episode is { } episode
                ? FormattableString.Invariant($"tv:{item.Title.Id}:{season}:{episode}")
                : FormattableString.Invariant($"{item.Title.Type}:{item.Title.Id}"),
            item.Title.Name,
            WidgetSubtitle(item),
            Math.Clamp(item.Percent, 0, 100),
            Art(item.Title.Backdrop ?? item.Title.Poster, "w300"))).ToArray();
        var signature = string.Join('|', items.Select(item =>
            $"{item.Key}~{item.Title}~{item.Subtitle}~{Math.Round(item.Percent).ToString(CultureInfo.InvariantCulture)}"));
        if (signature == widgetSignature) return;
        widgetSignature = signature;
        try { widget.Publish(items); }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException) { }
    }

    private static string WidgetSubtitle(LocalPlayback item)
    {
        var left = item.DurationSeconds is > 0 and var total && item.Seconds > 0
            ? $"quedan {Math.Max(1, (int)Math.Round((total - item.Seconds) / 60))} min"
            : $"{Math.Round(item.Percent)} %";
        return item.Title.Type == "tv" && item.Season is { } season && item.Episode is { } episode
            ? $"T{season} · E{episode} · {left}" : $"Película · {left}";
    }
}
