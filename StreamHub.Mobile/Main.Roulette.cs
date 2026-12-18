using StreamHub.Services;

namespace StreamHub.Mobile;

// «¿Qué veo?»: ruleta que elige al azar algo bien valorado de las plataformas del inicio del perfil
// (o de una sola), sin repetir lo que ya has visto ni lo que ya ha salido en esta tanda.
public sealed partial class Main
{
    private bool rouletteOpen;
    private bool rouletteSpinning;
    private string rouletteType = "any";
    private int? roulettePlatform;
    private LocalTitle? roulettePick;
    private string? rouletteMessage;
    private readonly HashSet<(string, int)> rouletteShown = [];

    private void OpenRoulette()
    {
        rouletteOpen = true;
        rouletteMessage = null;
    }

    private void CloseRoulette()
    {
        rouletteOpen = false;
        roulettePick = null;
        rouletteShown.Clear();
    }

    private async Task SpinRouletteAsync()
    {
        if (rouletteSpinning) return;
        rouletteSpinning = true;
        rouletteMessage = null;
        StateHasChanged();
        var started = DateTimeOffset.UtcNow;
        try
        {
            var profile = State.Profile;
            var providers = roulettePlatform is { } one ? [one] :
                HomePlatformChoices.Select(item => item.ProviderId).Where(id => id > 0).Distinct().ToArray();
            var seen = State.Recent.Select(item => (item.Title.Type, item.Title.Id)).ToHashSet();
            var types = rouletteType == "any" ? new[] { "movie", "tv" } : [rouletteType];
            LocalTitle? pick = null;
            for (var attempt = 0; attempt < 4 && pick is null; attempt++)
            {
                var type = types[Random.Shared.Next(types.Length)];
                var page = await Catalog.DiscoverAsync(type, profile.Language, profile.Region,
                    providerIds: providers.Length > 0 ? providers : null, page: Random.Shared.Next(1, attempt == 0 ? 6 : 3),
                    extraQuery: "vote_count.gte=150&vote_average.gte=6.5&sort_by=popularity.desc");
                var options = page.Results.Where(item => !string.IsNullOrWhiteSpace(item.PosterPath))
                    .Select(item => LocalTitle.From(item, type))
                    .Where(item => !seen.Contains((item.Type, item.Id)) && !rouletteShown.Contains((item.Type, item.Id)))
                    .ToArray();
                if (options.Length > 0) pick = options[Random.Shared.Next(options.Length)];
            }
            // Medio segundo largo de «giro» para que se note que ha elegido algo nuevo.
            var wait = TimeSpan.FromMilliseconds(900) - (DateTimeOffset.UtcNow - started);
            if (wait > TimeSpan.Zero) await Task.Delay(wait);
            if (pick is null) rouletteMessage = "No he encontrado nada nuevo con ese filtro. Prueba con otra plataforma.";
            else
            {
                rouletteShown.Add((pick.Type, pick.Id));
                roulettePick = pick;
            }
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            rouletteMessage = "No se ha podido consultar el catálogo. Revisa la conexión.";
        }
        finally
        {
            rouletteSpinning = false;
            StateHasChanged();
        }
    }

    private async Task WatchRoulettePickAsync()
    {
        if (roulettePick is not { } pick) return;
        CloseRoulette();
        await OpenAsync(pick);
    }
}
