using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StreamHub.Models;
using StreamHub.Services;

namespace StreamHub.Mobile;

public sealed partial class Main
{
    private const string DocumentariesView = "documentaries";
    private const int DocumentaryGenre = 99;
    private const int CrimeGenre = 80;
    private const int MaxCatalogPage = 500;
    private readonly Dictionary<string, CatalogListing> listings = [];
    private ElementReference catalogTail;
    private long catalogId;
    private bool observeCatalogTail;
    private LocalTitle[] documentaries = [];

    private sealed record CatalogFilter(string Section, string Type, int Profile, string Language, string Region,
        int Genre = 0, int Platform = 0)
    {
        public bool IsDocumentary => Section == DocumentariesView;
    }

    private sealed class CatalogListing(CatalogFilter filter, long id)
    {
        public CatalogFilter Filter { get; } = filter;
        public long Id { get; } = id;
        public List<LocalTitle> Items { get; } = [];
        public HashSet<int> Seen { get; } = [];
        public IReadOnlyList<Genre>? Genres { get; set; }
        public IReadOnlyList<WatchProvider>? Platforms { get; set; }
        public int Page { get; set; } = 1;
        public bool More { get; set; } = true;
        public bool Loading { get; set; }
        public LocalTitle[]? WeeklyTop { get; set; }
        public bool TopUsesPopularity { get; set; }
        public List<LocalTitle> PlatformWatchlist { get; set; } = [];
        public LocalTitle[] SagaFilms { get; set; } = [];
        public string? Error { get; set; }
    }

    private CatalogListing? CurrentCatalog => listings.GetValueOrDefault(view);

    private Task ExploreAsync(string kind) => OpenCatalogAsync(kind);

    private Task OpenDocumentariesAsync() => OpenCatalogAsync(DocumentariesView);

    private Task ExplorePlatformAsync(int id) =>
        OpenCatalogAsync(id == AnimeCatalog.CrunchyrollId ? "tv" : "movie", genre: 0, platform: id);

    private async Task OpenCatalogAsync(string section, string? type = null, int? genre = null, int? platform = null)
    {
        if (string.IsNullOrWhiteSpace(Configuration[MobileServices.TmdbKey]))
        {
            ShowSettings();
            notice = "Introduce el token de lectura de TMDB para activar el catálogo.";
            return;
        }

        var profile = State.Profile;
        var previous = listings.GetValueOrDefault(section);
        var old = previous?.Filter;
        if (old is not null && (old.Profile != profile.Id || old.Language != profile.Language || old.Region != profile.Region))
            old = null;
        var kind = type ?? old?.Type ?? (section == "tv" ? "tv" : "movie");
        var changedType = old?.Type != kind;
        var selection = new CatalogFilter(section, kind, profile.Id, profile.Language, profile.Region,
            genre ?? (changedType ? 0 : old!.Genre), platform ?? (changedType ? 0 : old!.Platform));
        var listing = previous?.Filter == selection && !previous.Loading
            ? previous
            : new CatalogListing(selection, ++catalogId);
        listings[section] = listing;

        Switch(section);
        var ct = Start();
        if (listing.More && listing.Items.Count > 0 && listing.Error is null) observeCatalogTail = true;
        var filters = LoadCatalogFiltersAsync(listing, ct);
        var results = listing.Items.Count == 0 && listing.More ? ReadCatalogPageAsync(listing, ct) : Task.CompletedTask;
        var weeklyTop = selection.Platform > 0 && listing.WeeklyTop is null
            ? LoadWeeklyTopAsync(listing, ct) : Task.CompletedTask;
        var watchlist = selection.Platform > 0 ? LoadPlatformWatchlistAsync(listing, ct) : Task.CompletedTask;
        await Task.WhenAll(filters, results, weeklyTop, watchlist);
    }

    private async Task LoadPlatformWatchlistAsync(CatalogListing listing, CancellationToken ct)
    {
        var filter = listing.Filter;
        try
        {
            var entries = await PlatformWeeklyTop.FilterAvailableAsync(Catalog, PendingLibraryItems,
                item => (item.Type, item.Id), filter.Platform, filter.Region, 20, ct);
            if (ct.IsCancellationRequested || CurrentCatalog != listing) return;
            listing.PlatformWatchlist = entries;
            await InvokeAsync(StateHasChanged);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task LoadWeeklyTopAsync(CatalogListing listing, CancellationToken ct)
    {
        var filter = listing.Filter;
        var result = await OptionalAsync(async () => await PlatformWeeklyTop.LoadAsync(Catalog,
            filter.Platform, filter.Language, filter.Region, ct));
        if (ct.IsCancellationRequested || CurrentCatalog != listing || result is null) return;
        listing.WeeklyTop = Cards(result.Items);
        listing.TopUsesPopularity = result.UsesPopularity;
        await InvokeAsync(StateHasChanged);
    }

    private PlatformInfo? SelectedCatalogPlatform
    {
        get
        {
            var listing = CurrentCatalog;
            if (listing is null || listing.Filter.Platform <= 0) return null;
            var id = listing.Filter.Platform;
            if (ProviderCatalog.All.FirstOrDefault(platform => platform.ProviderId == id) is { } known)
                return known;
            if (HomePlatformChoices.FirstOrDefault(platform => platform.ProviderId == id) is { } chosen)
                return new(chosen.Key, id, chosen.Name, chosen.Logo);
            var provider = listing.Platforms?.FirstOrDefault(platform => platform.ProviderId == id) ??
                platforms.FirstOrDefault(platform => platform.ProviderId == id);
            return new("other", id, provider?.ProviderName ?? "Plataforma seleccionada", provider?.LogoPath);
        }
    }

    private async Task LoadCatalogFiltersAsync(CatalogListing listing, CancellationToken ct)
    {
        var filter = listing.Filter;
        var genres = listing.Genres is not null || filter.IsDocumentary
            ? Task.FromResult<IReadOnlyList<Genre>?>(null)
            : OptionalAsync(async () => await Catalog.GetGenresAsync(filter.Type, filter.Language, ct));
        var platforms = listing.Platforms is not null
            ? Task.FromResult<IReadOnlyList<WatchProvider>?>(null)
            : OptionalAsync(async () => await Catalog.GetCatalogPlatformsAsync(filter.Type, filter.Language, filter.Region, ct));
        await Task.WhenAll(genres, platforms);
        if (ct.IsCancellationRequested) return;
        if (await genres is { } filterGenres)
            listing.Genres = filterGenres.Where(item => item.Id > 0 && !string.IsNullOrWhiteSpace(item.Name))
                .DistinctBy(item => item.Id).OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        if (await platforms is { } filterPlatforms)
            listing.Platforms = filterPlatforms.Where(item => item.ProviderId > 0 && !string.IsNullOrWhiteSpace(item.ProviderName))
                .DistinctBy(item => item.ProviderId).OrderBy(item => item.ProviderName, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private Task SetCatalogFilterAsync(ChangeEventArgs args, bool platform)
    {
        if (CurrentCatalog is not { } listing ||
            !int.TryParse(args.Value?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return Task.CompletedTask;
        return platform ? OpenCatalogAsync(view, platform: id) : OpenCatalogAsync(view, genre: id);
    }

    [JSInvokable]
    public Task LoadNextCatalogPageAsync(long id, int page) =>
        CurrentCatalog is { } listing && listing.Id == id && listing.Page == page && operation is not null
            ? InvokeAsync(() => ReadCatalogPageAsync(listing, operation.Token)) : Task.CompletedTask;

    private async Task ReadCatalogPageAsync(CatalogListing listing, CancellationToken ct)
    {
        if (listing.Loading || !listing.More || ct.IsCancellationRequested) return;
        listing.Loading = true;
        listing.Error = null;
        StateHasChanged();
        var filter = listing.Filter;
        var options = filter.Platform > 0 ? "with_watch_monetization_types=flatrate" : "";
        var genre = filter.Genre == 0 ? (int?)null : filter.Genre;
        if (filter.IsDocumentary)
        {
            if (genre == CrimeGenre)
                options = FormattableString.Invariant($"with_genres={DocumentaryGenre},{CrimeGenre}&{options}").TrimEnd('&');
            genre = filter.Genre == CrimeGenre ? null : DocumentaryGenre;
        }
        try
        {
            var emptyPages = 0;
            do
            {
                var number = listing.Page;
                var result = await Catalog.DiscoverAsync(filter.Type, filter.Language, filter.Region,
                    providerIds: filter.Platform > 0 ? [filter.Platform] : null, genreId: genre,
                    page: number, extraQuery: options, ct: ct);
                ct.ThrowIfCancellationRequested();
                var entries = Cards(result.Results, filter.Type).Where(item => listing.Seen.Add(item.Id)).ToArray();
                listing.Items.AddRange(entries);
                listing.Page++;
                listing.More = number < Math.Min(result.TotalPages, MaxCatalogPage);
                if (entries.Length > 0) break;
            } while (listing.More && ++emptyPages < 3);
            observeCatalogTail = listing.More && emptyPages < 3;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (TmdbException ex) when (!ct.IsCancellationRequested)
        {
            listing.Error = ex.Message.Contains("(401)", StringComparison.Ordinal)
                ? "TMDB rechazó el token. Revísalo en Ajustes."
                : "No se pudo cargar esta página del catálogo.";
        }
        finally
        {
            listing.Loading = false;
            if (!ct.IsCancellationRequested) StateHasChanged();
        }
    }

    private async Task<LocalTitle[]> LoadHomeDocumentariesAsync(string language, string region, CancellationToken ct)
    {
        var movie = OptionalAsync(async () => await Catalog.DiscoverAsync("movie", language, region, genreId: DocumentaryGenre, ct: ct));
        var tv = OptionalAsync(async () => await Catalog.DiscoverAsync("tv", language, region, genreId: DocumentaryGenre, ct: ct));
        await Task.WhenAll(movie, tv);
        var films = Cards((await movie)?.Results ?? [], "movie").Take(7);
        var series = Cards((await tv)?.Results ?? [], "tv").Take(7);
        return [.. films.Concat(series)];
    }
}
