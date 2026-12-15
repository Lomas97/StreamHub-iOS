using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StreamHub.Models;
using StreamHub.Services;

namespace StreamHub.Mobile;

public sealed partial class Main
{
    private string search = "", searchFilter = "", returnView = "home", libraryFilter = "list";
    private string libraryType = "movie";
    private string? sheet, heroLogo, detailLogo;
    private bool expanded, homeLoading, searching, showMoreHistory;
    private int heroIndex;
    private LocalTitle[] trending = [], movies = [], shows = [], recommendations = [], related = [], collection = [];
    private WatchProvider[] platforms = [];
    private (LocalTitle Title, EpisodeSummary Episode)[] upcoming = [];
    private PersonDetail? person;
    private int countdownSeconds;
    private CancellationTokenSource? countdown;
    private LocalTitle? Featured => trending.Take(5).ElementAtOrDefault(heroIndex);
    private IEnumerable<LocalPlayback> Continuing => State.Recent
        .Where(item => (item.Percent > 0 || item.Seconds > 0) && item.Percent < 100 && !item.HiddenFromContinue)
        .OrderByDescending(item => item.Date).DistinctBy(item => (item.Title.Type, item.Title.Id)).Take(10);
    private IReadOnlyList<string> SearchHistory
    {
        get
        {
            if (State.Data.Searches.TryGetValue(State.Profile.Id, out var history)) return history;
            var key = $"streamhub.searchHistory.{State.Profile.Id}";
            return State.Data.PreviousPreferences.TryGetValue(key, out var previous) && previous.ValueKind == JsonValueKind.Array
                ? [.. previous.EnumerateArray().Where(term => term.ValueKind == JsonValueKind.String)
                    .Select(term => term.GetString()!).Where(term => !string.IsNullOrWhiteSpace(term)).Take(8)]
                : [];
        }
    }
    private string ActiveTab => (view is "detail" or "person" ? returnView : view) switch
    {
        "movie" => "movie",
        "tv" => "tv",
        "documentaries" => "home",
        "search" => "search",
        "space" or "settings" or "list" or "history" or "calendar" => "space",
        _ => "home"
    };
    private string ProfileInitial => State.Profile.Name.Trim().FirstOrDefault().ToString().ToUpperInvariant();
    private string SearchTitle => searchFilter switch { "movie" => "Películas", "tv" => "Series", "person" => "Personas", _ => "Todo" };
    private static readonly (string Id, string Label)[] SearchKinds = [("", "Todo"), ("movie", "Películas"), ("tv", "Series"), ("person", "Personas")];
    private static readonly (string Id, string Label)[] LibraryTypes = [("movie", "Películas"), ("tv", "Series")];
    private static readonly (string Id, string Label)[] LibraryKinds =
        [("list", "Por ver"), ("seen", "Vistas"), ("favorites", "Favoritos"), ("collections", "Colecciones")];
    private LocalTitle[] VisibleLibraryItems => libraryFilter is "list" or "seen"
        ? [.. LibraryItems.Where(item => item.Type == libraryType)] : LibraryItems;
    private string PlaybackPreferenceLabel => PlaybackLanguage.IsPreference(State.Profile.PreferredPlaybackLanguage)
        ? HDFullPlaybackSelection.Label(State.Profile.PreferredPlaybackLanguage) : "Automático";

    private Task SelectDetailSeasonAsync(ChangeEventArgs args) =>
        int.TryParse(args.Value?.ToString(), out var number) &&
        detail?.Seasons?.Any(entry => entry.SeasonNumber == number) == true && number != season
            ? ChangeSeasonAsync(number) : Task.CompletedTask;
    private HashSet<int> finishedSeries = [];
    private HashSet<int> finishedMovies => State.Recent
        .Where(item => item.Title.Type == "movie" && item.Percent >= 100).Select(item => item.Title.Id).ToHashSet();
    private LocalTitle[] PendingLibraryItems
    {
        get
        {
            var movieIds = finishedMovies;
            return [.. State.List.Where(item => item.Type == "movie" ? !movieIds.Contains(item.Id) : !finishedSeries.Contains(item.Id))];
        }
    }
    private LocalTitle[] FilteredSearch => [.. titles.Where(item => searchFilter.Length == 0 || item.Type == searchFilter)];
    private LocalTitle[] LibraryItems => libraryFilter switch
    {
        "favorites" => [.. State.Favorites],
        "seen" => [.. State.List.Concat(State.Recent.Where(item => item.Percent >= 100).Select(item => item.Title))
            .Where(item => item.Type == "tv" ? finishedSeries.Contains(item.Id) : Seen(item))
            .DistinctBy(item => (item.Type, item.Id))],
        _ => PendingLibraryItems
    };
    private int StatsMovies => State.Recent.Count(item => item.Title.Type == "movie" && item.Percent >= 100);
    private int StatsSeries => State.Recent.Where(item => item.Title.Type == "tv" && item.Percent >= 100).Select(item => item.Title.Id).Distinct().Count();
    private int StatsEpisodes => State.Recent.Count(item => item.Title.Type == "tv" && item.Percent >= 100);
    private string StatsTime => State.ProfileStatistics.EffectiveSeconds is var seconds && seconds > 0
        ? $"{seconds / 3600:0.#} h" : "—";

    private Task NavigateAsync(string target)
    {
        ProviderPlayer.SelectionFeedback();
        return target switch
        {
            "movie" or "tv" => ExploreAsync(target),
            "search" => OpenSearchAsync(),
            "space" => OpenLibraryAsync("space"),
            _ => HomeAsync()
        };
    }

    private bool HideSeen => State.Data.HideSeenProfiles.Contains(State.Profile.Id);
    private LocalTitle[] VisibleHome(IEnumerable<LocalTitle> titles) =>
        titles.Where(item => !HideSeen || !IsCardSeen(item)).ToArray();
    private async Task ToggleHomeSeenAsync()
    {
        var id = State.Profile.Id;
        await State.ChangeAsync(data =>
        {
            if (!data.HideSeenProfiles.Add(id)) data.HideSeenProfiles.Remove(id);
        });
        if (HideSeen) await LoadFinishedSeriesAsync(State.Profile, CancellationToken.None);
    }

    private LocalTitle[] sagaFilms = [];
    private void ShowSaga(List<MediaSummary> films) => sagaFilms = Cards(films, "movie");

    private bool IsCardSeen(LocalTitle title) => title.Type == "tv" ? finishedSeries.Contains(title.Id) : title.Type == "movie" && Seen(title);
    private static string ShortDate(string? value) => DateOnly.TryParse(value, out var date)
        ? date.ToString("d MMM", CultureInfo.GetCultureInfo("es-ES")) : "Fecha pendiente";

    private static string PlaybackLabel(LocalPlayback entry)
    {
        var prefix = entry.Season is null ? "" : $"T{entry.Season} · E{entry.Episode} · ";
        var state = entry.Percent >= 100 ? "Visto" : $"{TimeSpan.FromSeconds(entry.Seconds):h\\:mm\\:ss}";
        return prefix + state;
    }

    private static string EpisodeMeta(EpisodeSummary ep) =>
        string.Join(" · ", new[] { ep.Runtime is > 0 ? $"{ep.Runtime} min" : null,
            ep.AirDate is not null ? ShortDate(ep.AirDate) : null }.Where(value => value is not null));

    private string PlayLabel(LocalTitle title) => detailType == "movie"
        ? Position(title) is { Percent: > 0 and < 100 } ? "Continuar" : "Reproducir"
        : episode > 0 ? $"Ver T{season} · E{episode}" : "Siguiente pendiente";

    private async Task ResumeAsync(LocalPlayback item)
    {
        await OpenAsync(item.Title, item.Season, item.Episode);
        if (item.Title.Type == "movie" && detail?.Id == item.Title.Id) await PlayAsync();
    }

    private async Task OpenFeaturedAsync(LocalTitle item)
    {
        await OpenAsync(item);
        if (item.Type == "movie" && detail?.Id == item.Id) await PlayAsync();
    }

    private string? previewTitle, previewKey, sourceIssue, hdfullIssue;
    private CancellationTokenSource? previewWork;
    private string sourceGroup = "";
    private readonly Dictionary<Uri, string> rejected = [];
    private static readonly (string Code,string Label)[] Groups =
        [("es-ES","Castellano"), ("en-US","VOSE"), ("es-MX","Latino"), ("server","En servidor")];

    private static string GroupFor(PlaybackSource item) => MobilePlaybackOrder.Group(item);

    private static string LanguageLabel(PlaybackSource item) =>
        Groups.First(group => group.Code == GroupFor(item)).Label;
    private void OpenEpisodeSheet() => sheet = "episodes";

    private async Task PlayEpisodeFromPanelAsync(int number)
    {
        CloseSheet();
        await ChangeEpisode(number);
    }

    private Task OpenNativePanelAsync(string currentSession, string panel) => InvokeAsync(() =>
    {
        if (session != currentSession) return;
        if (panel == "episodes" && detailType == "tv") OpenEpisodeSheet();
        if (panel == "sources") OpenSourceSheet();
        StateHasChanged();
    });

    private void OpenSourceSheet()
    {
        sourceGroup = source is null ? "" : GroupFor(source);
        sheet = "sources";
    }

    private Task PlaybackIssueAsync(string current, Uri url, string message) => InvokeAsync(() =>
    {
        if (session != current || source?.Url != url) return;
        rejected[url] = message;
        sourceIssue = message;
        OpenSourceSheet();
        if (options.Count(o => GroupFor(o) == sourceGroup) == 1) sourceGroup = "";
        StateHasChanged();
    });

    private void ClosePreview()
    {
        previewWork?.Cancel();
        previewWork = null;
        previewTitle = previewKey = null;
    }

    [JSInvokable]
    public async Task PreviewAsync(string kind, int id, string name)
    {
        if (kind is not ("movie" or "tv") || id <= 0 || sheet is not null || source is not null) return;
        ClosePreview();
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        previewWork = request;
        previewTitle = name;
        StateHasChanged();
        try
        {
            foreach (var lang in new[] { State.Profile.Language, "en-US" }.Distinct())
            {
                var clips = await Catalog.GetVideosAsync(kind, id, lang, request.Token);
                if (previewWork != request) return;
                var clip = clips.Where(c => c.Site == "YouTube" && c.Type is "Trailer" or "Teaser" &&
                    c.Key is { Length: 11 } && c.Key.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-'))
                    .OrderByDescending(c => c.Type == "Trailer").FirstOrDefault();
                if (clip is null) continue;
                previewKey = clip.Key;
                break;
            }
        }
        catch (Exception ex) when (ex is TmdbException or HttpRequestException or JsonException or OperationCanceledException) { }
        finally
        {
            if (previewWork == request)
            {
                previewWork = null;
                StateHasChanged();
            }
        }
    }

    private async Task FullPreviewAsync()
    {
        if (previewKey is not { } key) return;
        ClosePreview();
        try { await ProviderPlayer.OpenAsync(new Uri($"https://www.youtube.com/watch?v={key}"), "Tráiler"); }
        catch (InvalidOperationException) { notice = "No se pudo abrir el tráiler."; }
    }

    private static string SourceName(PlaybackSource option) => option.SourceId switch
    {
        "hdfull" => "HDFull TV · " + (option.Url?.IdnHost switch
        {
            "hqq.tv" => "Waaw", "streamtape.com" => "Streamtape", "vidmoly.biz" => "Vidmoly",
            "powvideo.org" or "powwideo.org" => "Powvideo", "streamplay.to" => "Streamplay",
            _ => option.Provider ?? option.Url?.IdnHost
        }),
        NativePageAddresses.VivariumId => "Vivarium",
        NativePageAddresses.CuevanaId => "Cuevana (página)",
        _ => option.Provider ?? option.Url?.IdnHost ?? "Fuente directa"
    };

    private void CloseSheet() => sheet = null;
    private void OnDirectError() => notice = "No se pudo reproducir esta fuente. Elige otro servidor.";
    private async Task ChooseSubtitleAsync(ChangeEventArgs args)
    {
        var selected = args.Value?.ToString();
        if (selected is not ("es" or "en" or "off") || detail is null) return;
        var revision = ++subtitleRevision;
        subtitleLookup?.Cancel();
        var playback = session;
        preferredSubtitle = selected;
        subtitles = [];
        if (selected == "off") notice = null;
        var key = $"{State.Profile.Id}:{detailType}:{detail.Id}";
        var sourceId = source?.SourceId;
        var audio = preferredAudio;
        var offset = subtitleOffset;
        await State.ChangeAsync(data => data.PlaybackPreferences[key] = new(sourceId, audio, selected, offset));
        if (selected != "off" && revision == subtitleRevision && playback == session)
            await LoadSubtitlesAsync(revision, playback, selected);
    }

    internal static string? Art(string? path, string size = "w342") =>
        path is { Length: > 1 } && path[0] == '/' && path[1] != '/'
            ? $"https://image.tmdb.org/t/p/{size}{path}" : null;

    private static LocalTitle[] Cards(IEnumerable<MediaSummary> items, string? kind = null) =>
        [.. items.Where(item => !item.Adult && item.Id > 0 &&
            (kind is not null || item.MediaType is "movie" or "tv"))
            .Select(item => LocalTitle.From(item, kind ?? "movie")).DistinctBy(item => (item.Type, item.Id))];

    private async Task<HomeData> LoadHomeDataAsync(CancellationToken ct)
    {
        var profile = State.Profile;
        var previous = State.Recent.FirstOrDefault()?.Title;
        var week = OptionalAsync(async () => await Catalog.GetTrendingAsync("all", profile.Language, ct));
        var films = OptionalAsync(async () => await Catalog.DiscoverAsync("movie", profile.Language, profile.Region, ct: ct));
        var series = OptionalAsync(async () => await Catalog.DiscoverAsync("tv", profile.Language, profile.Region, ct: ct));
        var suggestions = previous is null ? Task.FromResult<TmdbPage<MediaSummary>?>(null) :
            OptionalAsync(async () => await Catalog.GetListAsync($"{previous.Type}/{previous.Id}/recommendations",
                $"language={Uri.EscapeDataString(profile.Language)}", ct));
        await Task.WhenAll(week, films, series, suggestions);
        return new(Cards((await week)?.Results ?? []), Cards((await films)?.Results ?? [], "movie"),
            Cards((await series)?.Results ?? [], "tv"), Cards((await suggestions)?.Results ?? [], previous?.Type));
    }

    private sealed record HomeData(LocalTitle[] Trending, LocalTitle[] Movies, LocalTitle[] Shows, LocalTitle[] Recommendations);

    private async Task HomeAsync()
    {
        Switch("home");
        if (string.IsNullOrWhiteSpace(Configuration[MobileServices.TmdbKey]))
        {
            ShowSettings();
            notice = "Introduce el token de lectura de TMDB para activar el catálogo.";
            return;
        }
        var ct = Start();
        sagaFilms = [];
        homeLoading = trending.Length == 0;
        var library = LoadFinishedSeriesAsync(State.Profile, ct, onlyWatchlist: !HideSeen);
        try
        {
            var home = await LoadHomeDataAsync(ct);
            ct.ThrowIfCancellationRequested();
            trending = home.Trending;
            movies = home.Movies;
            shows = home.Shows;
            recommendations = home.Recommendations;
            heroIndex = Math.Min(heroIndex, Math.Max(0, Math.Min(5, trending.Length) - 1));
            homeLoading = false;
            if (trending.Length + movies.Length + shows.Length == 0) notice = "No se pudo cargar el catálogo.";
            await InvokeAsync(StateHasChanged);
            await Task.WhenAll(UpdateHeroAsync(ct), LoadCalendarAsync(ct), UpdateHomeDocumentariesAsync(ct), library);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task UpdateHeroAsync(CancellationToken ct)
    {
        if (Featured is not { } title) return;
        var language = State.Profile.Language;
        var logo = OptionalAsync(() => Catalog.GetTitleLogoAsync(title.Type, title.Id, language, ct));
        var providers = OptionalAsync(() => Catalog.GetWatchProvidersAsync(title.Type, title.Id, State.Profile.Region, ct));
        var selected = OptionalAsync(() => Catalog.GetDetailAsync(title.Type, title.Id, language, ct));
        await Task.WhenAll(logo, providers, selected);
        if (ct.IsCancellationRequested || Featured != title) return;
        heroLogo = await logo;
        platforms = [.. ((await providers)?.Flatrate ?? []).DistinctBy(item => item.ProviderId)];
        var detail = await selected;
        var parts = detail?.Collection?.Id is > 0
            ? await OptionalAsync(() => Catalog.GetCollectionAsync(detail.Collection.Id, language, ct)) : null;
        if (ct.IsCancellationRequested || Featured != title) return;
        collection = Cards(parts?.Parts ?? [], "movie");
        await InvokeAsync(StateHasChanged);
    }

    private async Task MoveHeroAsync(int index)
    {
        heroIndex = index;
        heroLogo = null;
        await UpdateHeroAsync(operation?.Token ?? CancellationToken.None);
    }

    private string? calendarDate;
    private async Task LoadCalendarAsync(CancellationToken ct)
    {
        var language = State.Profile.Language;
        var profile = State.Profile.Id;
        var entries = new List<(LocalTitle Title, EpisodeSummary Episode)>();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var followed = State.FollowedSeries().Distinct().ToArray();
        foreach (var group in followed.Chunk(5))
        {
            var results = await Task.WhenAll(group.Select(async id =>
            {
                var detail = await OptionalAsync(() => Catalog.GetDetailAsync("tv", id, language, ct));
                if (detail?.NextEpisodeToAir is not { } next) return Array.Empty<(LocalTitle, EpisodeSummary)>();
                var season = await OptionalAsync(() => Catalog.GetSeasonAsync(id, next.SeasonNumber, language, ct));
                var title = LocalTitle.From(detail, "tv");
                return new[] { next }.Concat(season?.Episodes ?? [])
                    .DistinctBy(ep => (ep.SeasonNumber, ep.EpisodeNumber))
                    .Where(ep => DateOnly.TryParse(ep.AirDate, out var date) && date >= today)
                    .Select(ep => (title, ep)).ToArray();
            }));
            if (ct.IsCancellationRequested || State.Profile.Id != profile) return;
            entries.AddRange(results.SelectMany(x => x));
        }
        upcoming = entries.OrderBy(item => item.Episode.AirDate, StringComparer.Ordinal).ToArray();
        calendarDate = null;
        await InvokeAsync(StateHasChanged);
    }

    private async Task OpenCalendarAsync()
    {
        Switch("calendar");
        var ct = Start();
        await LoadCalendarAsync(ct);
    }

    private async Task UpdateHomeDocumentariesAsync(CancellationToken ct)
    {
        var result = await LoadHomeDocumentariesAsync(State.Profile.Language, State.Profile.Region, ct);
        if (!ct.IsCancellationRequested)
        {
            documentaries = result;
            await InvokeAsync(StateHasChanged);
        }
    }

    private async Task OpenSearchAsync()
    {
        Switch("search");
        if (trending.Length == 0 && !string.IsNullOrWhiteSpace(Configuration[MobileServices.TmdbKey]))
            trending = Cards((await OptionalAsync(async () => await Catalog.GetTrendingAsync("all", State.Profile.Language)))?.Results ?? []);
        if (!string.IsNullOrWhiteSpace(search)) await SearchAsync();
    }

    private async Task SearchAsync()
    {
        var ct = Start();
        var query = search.Trim();
        titles = [];
        searching = query.Length >= 2;
        notice = null;
        if (!searching || string.IsNullOrWhiteSpace(Configuration[MobileServices.TmdbKey])) { searching = false; return; }
        try
        {
            await Task.Delay(260, ct);
            var response = await Catalog.SearchMultiAsync(query, State.Profile.Language, ct: ct);
            ct.ThrowIfCancellationRequested();
            titles = [.. response.Results.Where(item => !item.Adult && item.Id > 0 && item.MediaType is "movie" or "tv" or "person")
                .Select(item => LocalTitle.From(item, "movie"))];
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (TmdbException ex) when (!ct.IsCancellationRequested) { CatalogError(ex); }
        finally { if (!ct.IsCancellationRequested) searching = false; }
    }

    private Task ClearSearchAsync()
    {
        search = "";
        return SearchAsync();
    }

    private async Task SearchHistoryAsync(string query)
    {
        search = query;
        await SearchAsync();
    }

    private Task RememberSearchAsync()
    {
        var term = search.Trim();
        var id = State.Profile.Id;
        var history = SearchHistory;
        return term.Length < 2 ? Task.CompletedTask : State.ChangeAsync(data =>
        {
            var recent = data.Searches.GetValueOrDefault(id) ?? history;
            data.Searches[id] = [.. new[] { term }.Concat(recent.Where(value =>
                !string.Equals(value, term, StringComparison.OrdinalIgnoreCase))).Take(8)];
        });
    }

    private async Task OpenCardAsync(LocalTitle title)
    {
        if (view == "search") await RememberSearchAsync();
        await OpenAsync(title);
    }

    private void RememberReturn()
    {
        if (view is "home" or "movie" or "tv" or DocumentariesView or "search" or "space" or "list" or "history" or "calendar")
            returnView = view;
    }

    private Task BackAsync() => (view switch
    {
        "settings" or "list" or "history" or "calendar" => "space",
        DocumentariesView => "home",
        _ => returnView
    }) switch
    {
        "search" => OpenSearchAsync(),
        "movie" => ExploreAsync("movie"),
        "tv" => ExploreAsync("tv"),
        DocumentariesView => OpenDocumentariesAsync(),
        "list" => OpenLibraryAsync("list"),
        "history" => OpenLibraryAsync("history"),
        "calendar" => OpenCalendarAsync(),
        "space" => OpenLibraryAsync("space"),
        _ => HomeAsync()
    };

    private async Task OpenPersonAsync(LocalTitle entry)
    {
        RememberReturn();
        Switch("person");
        person = null;
        var ct = Start();
        var result = await OptionalAsync(() => Catalog.GetPersonAsync(entry.Id, State.Profile.Language, ct));
        if (ct.IsCancellationRequested) return;
        person = result;
        notice = result is null ? "Ficha no disponible." : null;
    }

    private async Task LoadDetailExtrasAsync(MediaDetail item, string type, CancellationToken ct)
    {
        var language = State.Profile.Language;
        var logo = OptionalAsync(() => Catalog.GetTitleLogoAsync(type, item.Id, language, ct));
        var providers = OptionalAsync(() => Catalog.GetWatchProvidersAsync(type, item.Id, State.Profile.Region, ct));
        var more = OptionalAsync(async () => await Catalog.GetListAsync($"{type}/{item.Id}/recommendations",
            $"language={Uri.EscapeDataString(language)}", ct));
        await Task.WhenAll(logo, providers, more);
        if (ct.IsCancellationRequested || view != "detail" || detail != item) return;
        detailLogo = await logo;
        watchProviders = await providers;
        related = Cards((await more)?.Results ?? [], type);
        await InvokeAsync(StateHasChanged);
    }

    private static async Task<T?> OptionalAsync<T>(Func<Task<T?>> load) where T : class
    {
        try { return await load(); }
        catch (Exception ex) when (ex is TmdbException or OperationCanceledException) { return null; }
    }

    private LocalPlayback? Position(LocalTitle title, int? season = null, int? episode = null) =>
        State.Recent.FirstOrDefault(item => item.Title.Id == title.Id && item.Title.Type == title.Type &&
            item.Season == season && item.Episode == episode);

    private bool OnList(LocalTitle title) => State.List.Any(item => item.Id == title.Id && item.Type == title.Type);
    private bool IsFavorite(LocalTitle title) => State.Favorites.Any(item => item.Id == title.Id && item.Type == title.Type);
    private bool Seen(LocalTitle title, int? season = null, int? episode = null) => Position(title, season, episode)?.Percent >= 100;
    private bool SeasonComplete(SeasonSummary value) => value.EpisodeCount > 0 &&
        State.Recent.Count(item => item.Title.Type == "tv" && item.Title.Id == detail?.Id &&
            item.Season == value.SeasonNumber && item.Percent >= 100) >= value.EpisodeCount;
    private static bool IsAired(EpisodeSummary item) =>
        !DateOnly.TryParse(item.AirDate, out var air) || air <= DateOnly.FromDateTime(DateTime.Today);
    private int NextPending(LocalTitle title) => episodes.FirstOrDefault(item => IsAired(item) &&
        !Seen(title, season, item.EpisodeNumber))?.EpisodeNumber ?? 0;

    private Task MarkAsync(LocalTitle title, int? currentSeason, int? currentEpisode, bool watched) => State.ChangeAsync(data =>
    {
        if (!data.History.TryGetValue(data.ProfileId, out var history)) data.History[data.ProfileId] = history = [];
        var index = history.FindIndex(item => item.Title.Id == title.Id && item.Title.Type == title.Type &&
            item.Season == currentSeason && item.Episode == currentEpisode);
        var now = DateTimeOffset.UtcNow;
        var reset = watched ? (index < 0 ? null : history[index].LastReset) : now;
        if (index >= 0) history.RemoveAt(index);
        history.Insert(0, new(title, currentSeason, currentEpisode, 0, watched ? 100 : 0, now, ResetAt: reset));
    });

    private async Task MarkSeasonAsync(LocalTitle title)
    {
        var aired = episodes.Where(IsAired).Select(item => item.EpisodeNumber).Where(number => !Seen(title, season, number)).ToArray();
        if (aired.Length == 0) return;
        var currentSeason = season;
        await State.ChangeAsync(data =>
        {
            if (!data.History.TryGetValue(data.ProfileId, out var history)) data.History[data.ProfileId] = history = [];
            var previous = history.Where(item => item.Title.Id == title.Id && item.Title.Type == "tv" &&
                item.Season == currentSeason && item.Episode is { } number && aired.Contains(number))
                .ToDictionary(item => item.Episode!.Value);
            history.RemoveAll(item => item.Title.Id == title.Id && item.Title.Type == "tv" &&
                item.Season == currentSeason && item.Episode is { } number && previous.ContainsKey(number));
            history.InsertRange(0, aired.Select(number => new LocalPlayback(title, currentSeason, number, 0, 100,
                DateTimeOffset.UtcNow, ResetAt: previous.GetValueOrDefault(number)?.LastReset)));
        });
    }

    private async Task NextEpisodeAsync()
    {
        if (detail is null || detailType != "tv") return;
        var title = LocalTitle.From(detail, "tv");
        var next = episodes.FirstOrDefault(item => item.EpisodeNumber > episode && IsAired(item) &&
            !Seen(title, season, item.EpisodeNumber));
        if (next is not null) { await ChangeEpisode(next.EpisodeNumber); return; }
        foreach (var candidate in detail.Seasons?.Where(item => item.SeasonNumber > season && !SeasonComplete(item)).ToArray() ?? [])
        {
            await ChangeSeasonAsync(candidate.SeasonNumber);
            var number = NextPending(title);
            if (number > 0) { await ChangeEpisode(number); return; }
        }
    }

    private void CancelCountdown()
    {
        countdown?.Cancel();
        countdownSeconds = 0;
    }

    private async Task CountDownAsync(string playing)
    {
        CancelCountdown();
        if (detailType != "tv" || playbackAutoNextSeconds == 0) return;
        using var timer = new CancellationTokenSource();
        countdown = timer;
        try
        {
            for (var i = playbackAutoNextSeconds; i > 0; i--)
            {
                if (playing != session || view != "detail") return;
                countdownSeconds = i;
                await InvokeAsync(StateHasChanged);
                await Task.Delay(1000, timer.Token);
            }
            if (playing == session) await NextEpisodeAsync();
        }
        catch (OperationCanceledException) when (timer.IsCancellationRequested) { }
        finally
        {
            if (countdown == timer)
            {
                countdown = null;
                countdownSeconds = 0;
                await InvokeAsync(StateHasChanged);
            }
        }
    }

    private int AutoNext => State.AutoNextPreference(State.Profile.Id) ?? 5;

    private Task ChangeAutoNextAsync(ChangeEventArgs args)
    {
        if (!int.TryParse(args.Value?.ToString(), out var delay) || !SyncExperience.ValidAutoNext(delay))
            return Task.CompletedTask;
        var id = State.Profile.Id;
        return State.ChangeAsync(data =>
        {
            data.Experience[id] = (data.Experience.GetValueOrDefault(id) ?? new()) with { AutoNextSeconds = delay };
        });
    }

    private bool ReducedMotion => State.Data.ReducedMotion.Contains(State.Profile.Id);
    private Task ReduceMotionAsync(ChangeEventArgs e) => State.ChangeAsync(data =>
    {
        if (e.Value is true) data.ReducedMotion.Add(data.ProfileId);
        else data.ReducedMotion.Remove(data.ProfileId);
    });

    private async Task OpenTrailerAsync()
    {
        if (detail is null) return;
        var items = await OptionalAsync(async () => await Catalog.GetVideosAsync(detailType, detail.Id, State.Profile.Language));
        var clip = items?.FirstOrDefault(item => item.Site == "YouTube" && item.Type is "Trailer" or "Teaser" &&
            item.Key.Length == 11 && item.Key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'));
        if (clip is null) { notice = "No hay avance disponible para este título."; return; }
        try { await ProviderPlayer.OpenAsync(new Uri($"https://www.youtube.com/watch?v={clip.Key}"), "Tráiler"); }
        catch (InvalidOperationException) { notice = "No se pudo abrir el tráiler."; }
    }

    private async Task OpenVivariumAsync()
    {
        if (detail is not { } item) return;
        var currentSeason = season;
        var currentEpisode = episode;
        var type = detailType;
        var targetEpisode = currentEpisode > 0 ? currentEpisode : type == "tv" ? NextPending(LocalTitle.From(item, type)) : 0;
        if (type == "tv" && targetEpisode <= 0) return;
        var english = await OptionalAsync(() => Catalog.GetDetailAsync(type, item.Id, "en-US"));
        if (view != "detail" || detail != item || currentSeason != season || currentEpisode != episode) return;
        var slug = item.Id == 214582 && type == "tv" ? "the-devils-plan" :
            VivariumSlug(english?.DisplayTitle ?? item.OriginalName ?? item.OriginalTitle ?? item.DisplayTitle);
        if (slug.Length == 0) slug = VivariumSlug(item.DisplayTitle);
        if (slug.Length == 0) { notice = "No se pudo construir la ficha de Vivarium para este título."; return; }
        var address = type == "tv"
            ? FormattableString.Invariant($"https://vivarium.st/s/{slug}-{item.Id}?w=1&s={currentSeason}&e={targetEpisode}")
            : $"https://vivarium.st/m/{slug}-{item.Id}?w=1";
        try { await ProviderPlayer.OpenAsync(new Uri(address), "Vivarium"); }
        catch (InvalidOperationException) { notice = "No se pudo abrir Vivarium."; }
    }

    private async Task LoadIntroAsync(SourceQuery query, string playbackSession, CancellationToken ct)
    {
        if (State.Data.Experience.GetValueOrDefault(State.Profile.Id)?.SkipSegments == false) return;
        try
        {
            var segments = await IntroDb.FindAsync(query.ImdbId, query.MediaType, playingEpisode, ct);
            if (ct.IsCancellationRequested || session != playbackSession) return;
            skipSegments = segments;
            await InvokeAsync(StateHasChanged);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException) { }
    }

    private static string VivariumSlug(string name) => Regex.Replace(string.Concat(name.Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).ToLowerInvariant()
        .Replace("’", "").Replace("'", ""), "[^a-z0-9]+", "-").Trim('-');

    private string? Certification(MediaDetail item) => detailType == "tv"
        ? item.ContentRatings?.Results.FirstOrDefault(entry => entry.Region == State.Profile.Region)?.Rating
        : item.ReleaseCertifications?.Results.FirstOrDefault(entry => entry.Region == State.Profile.Region)?.Dates
            .Select(entry => entry.Certification).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private async Task PlayTitleAsync(LocalTitle title)
    {
        if (detailType == "movie") { await PlayAsync(); return; }
        var selected = episode > 0 ? episode : NextPending(title);
        if (selected > 0) await ChangeEpisode(selected);
        else await NextEpisodeAsync();
    }
}
