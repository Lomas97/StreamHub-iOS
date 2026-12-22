using StreamHub.Models;
using StreamHub.Services;

namespace StreamHub.Mobile;

// Plataformas de Inicio por perfil: elegidas entre los proveedores de TMDb de la región, en el orden del usuario.
public sealed partial class Main
{
    private WatchProvider[] homeCatalog = [];
    private string homePlatformFilter = "";
    private bool loadingHomeCatalog;

    private static LocalHomePlatform[] DefaultHomePlatforms =>
        [.. ProviderCatalog.All.Select(item => new LocalHomePlatform(item.Key, item.ProviderId, item.Name, item.Logo))];

    private bool CustomHomePlatforms => State.Data.HomePlatforms.ContainsKey(State.Profile.Id);

    private IReadOnlyList<LocalHomePlatform> HomePlatformChoices =>
        State.Data.HomePlatforms.TryGetValue(State.Profile.Id, out var saved)
            ? [.. saved.Select(item => item.Logo is null && ProviderCatalog.All.FirstOrDefault(known => known.ProviderId == item.ProviderId) is { Logo: { } logo }
                ? item with { Logo = logo } : item)]
            : DefaultHomePlatforms;

    private IEnumerable<WatchProvider> AvailableHomePlatforms => homeCatalog
        .Where(item => HomePlatformChoices.All(chosen => chosen.ProviderId != item.ProviderId &&
            !string.Equals(chosen.Name, item.ProviderName, StringComparison.CurrentCultureIgnoreCase)))
        .Where(item => homePlatformFilter.Length == 0 ||
            item.ProviderName.Contains(homePlatformFilter.Trim(), StringComparison.CurrentCultureIgnoreCase));

    private Task SaveHomePlatformsAsync(List<LocalHomePlatform> platforms)
    {
        var id = State.Profile.Id;
        return State.ChangeAsync(data => data.HomePlatforms[id] = platforms);
    }

    private Task MoveHomePlatformAsync(int index, int direction)
    {
        var list = HomePlatformChoices.ToList();
        var target = index + direction;
        if (index < 0 || target < 0 || target >= list.Count) return Task.CompletedTask;
        (list[index], list[target]) = (list[target], list[index]);
        return SaveHomePlatformsAsync(list);
    }

    private Task RemoveHomePlatformAsync(int index)
    {
        var list = HomePlatformChoices.ToList();
        if (index < 0 || index >= list.Count) return Task.CompletedTask;
        list.RemoveAt(index);
        return SaveHomePlatformsAsync(list);
    }

    private Task AddHomePlatformAsync(WatchProvider provider) =>
        SaveHomePlatformsAsync([.. HomePlatformChoices, new LocalHomePlatform(
            ProviderCatalog.All.FirstOrDefault(item => item.ProviderId == provider.ProviderId)?.Key ??
                FormattableString.Invariant($"tmdb-{provider.ProviderId}"),
            provider.ProviderId, provider.ProviderName, provider.LogoPath)]);

    private Task OpenSagasAsync()
    {
        Switch("sagas");
        sagaFilms = [];
        return Task.CompletedTask;
    }

    private Task ResetHomePlatformsAsync()
    {
        var id = State.Profile.Id;
        return State.ChangeAsync(data => data.HomePlatforms.Remove(id));
    }

    private async Task LoadHomeCatalogAsync()
    {
        if (loadingHomeCatalog) return;
        loadingHomeCatalog = true;
        try
        {
            var profile = State.Profile;
            var lists = await Task.WhenAll(new[] { "movie", "tv" }.Select(type =>
                OptionalAsync(async () => await Catalog.GetCatalogPlatformsAsync(type, profile.Language, profile.Region, CancellationToken.None))));
            // Orden de importancia de TMDb en la región; después, por nombre.
            homeCatalog = [.. lists.SelectMany(list => list ?? []).GroupBy(item => item.ProviderId)
                .Select(group => (Provider: group.First(), Priority: group.Min(item => item.DisplayPriority ?? int.MaxValue)))
                .OrderBy(item => item.Priority).ThenBy(item => item.Provider.ProviderName, StringComparer.CurrentCultureIgnoreCase)
                .Select(item => item.Provider)];
        }
        finally { loadingHomeCatalog = false; }
    }
}
