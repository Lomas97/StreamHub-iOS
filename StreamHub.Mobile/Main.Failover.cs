using Microsoft.AspNetCore.Components;
using StreamHub.Services;

namespace StreamHub.Mobile;

// Servidor automático y salud de servidores: al pulsar Reproducir, si el visor detecta que el servidor falla, se
// abre el siguiente (mismo idioma primero, saltando los que han fallado hace poco). Lo que funciona o falla se
// recuerda en este dispositivo y ordena el selector.
public sealed partial class Main
{
    [Inject] private ServerHealth Health { get; set; } = default!;

    private const int MaxAutomaticAttempts = 4;
    private bool automaticFailover;
    private int automaticAttempts;

    private void StartAutomaticFailover()
    {
        automaticFailover = true;
        automaticAttempts = 0;
    }

    private int? NextAutomaticSource()
    {
        if (source is null) return null;
        var group = GroupFor(source);
        return options.Select((item, index) => (item, index))
            .Where(x => x.index != sourceIndex && x.item.Mode is PlaybackMode.Embed or PlaybackMode.DesktopPage && x.item.Url is { } url &&
                url != source.Url && !rejected.ContainsKey(url) && !EmbedAvailability.IsUnavailable(x.item))
            .OrderByDescending(x => GroupFor(x.item) == group)
            .ThenBy(x => ServerKnownBad(x.item))
            .ThenBy(x => Health.Rank(x.item) == 3)
            .ThenBy(x => x.index < sourceIndex)
            .ThenBy(x => x.index)
            .Select(x => (int?)x.index).FirstOrDefault();
    }

    private Func<Task>? AutomaticNextFor(string current) =>
        !automaticFailover || automaticAttempts >= MaxAutomaticAttempts || NextAutomaticSource() is null ? null :
        () => InvokeAsync(async () =>
        {
            if (session != current || source is not { } failed) return;
            Health.Failure(failed);
            if (failed.Url is { } url) rejected[url] = "No funcionó: se probó el siguiente";
            automaticAttempts++;
            if (NextAutomaticSource() is { } next)
            {
                notice = $"{SourceName(failed)} no funcionó. Probando {SourceName(options[next])}…";
                await ChangeSource(next, automatic: true);
            }
            StateHasChanged();
        });

    private void RecordSourceWorked(PlaybackSource option)
    {
        Health.Success(option);
        automaticFailover = false;
        if (notice?.EndsWith("…", StringComparison.Ordinal) == true && notice.Contains("Probando", StringComparison.Ordinal)) notice = null;
    }

    private string? HealthNote(PlaybackSource option) => Health.Note(option);

    // Botón del visor nativo en reproductores embebidos: saltar intro o resumen (IntroDB) y, al llegar a los
    // créditos (o al último minuto), pasar al siguiente episodio.
    private ViewerShortcut? ViewerShortcutAt(string current, double seconds, double duration)
    {
        if (session != current) return null;
        foreach (var part in skipSegments)
        {
            if (part.Kind is "intro" or "recap" && seconds >= part.Start && seconds < part.End - 2)
                return new(part.Kind == "intro" ? "Saltar intro" : "Saltar resumen", SeekTo: part.End);
        }
        if (detailType != "tv" || duration < 300) return null;
        var credits = skipSegments.Where(part => part.Kind is not ("intro" or "recap")).Select(part => (double?)part.Start).FirstOrDefault();
        var from = credits is > 60 ? credits.Value : duration - 60;
        return seconds >= from && seconds < duration - 1
            ? new("Siguiente episodio ›", Run: () => InvokeAsync(NextEpisodeAsync))
            : null;
    }
}
