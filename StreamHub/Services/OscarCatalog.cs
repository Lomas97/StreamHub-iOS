using System.Globalization;
using System.Text;
using StreamHub.Models;

namespace StreamHub.Services;

internal static class OscarCatalog
{
    // Official ceremony records: https://www.oscars.org/oscars/ceremonies/2026
    internal const int LatestEdition = 2026;

    internal sealed record Film(string Title, int ReleaseYear, string? AlternateTitle = null);

    internal static IReadOnlyList<Film> Latest { get; } =
    [
        new("One Battle after Another", 2025), new("Sinners", 2025),
        new("Hamnet", 2025), new("Marty Supreme", 2025),
        new("Sentimental Value", 2025, "Affeksjonsverdi"),
        new("Frankenstein", 2025), new("Bugonia", 2025), new("F1", 2025, "F1 The Movie"),
        new("The Secret Agent", 2025, "O Agente Secreto"), new("Train Dreams", 2025),
        new("Sirāt", 2025), new("Weapons", 2025), new("Blue Moon", 2025),
        new("If I Had Legs I'd Kick You", 2025), new("Song Sung Blue", 2025),
        new("It Was Just an Accident", 2025, "Un simple accident"), new("The Voice of Hind Rajab", 2025),
        new("KPop Demon Hunters", 2025), new("Elio", 2025), new("Zootopia 2", 2025),
        new("Arco", 2025), new("Little Amélie or the Character of Rain", 2025, "Amélie et la Métaphysique des tubes"),
        new("Kokuho", 2025), new("The Smashing Machine", 2025), new("The Ugly Stepsister", 2025, "Den stygge stesøsteren"),
        new("The Perfect Neighbor", 2025)
    ];

    // Selections from the Academy ceremony records.
    internal static IReadOnlyList<Film> HistoricalHighlights { get; } =
    [
        new("The Shawshank Redemption", 1994), new("Pulp Fiction", 1994), new("Forrest Gump", 1994),
        new("The Lord of the Rings: The Fellowship of the Ring", 2001), new("A Beautiful Mind", 2001),
        new("Avatar", 2009), new("Up", 2009), new("Inglourious Basterds", 2009),
        new("Arrival", 2016), new("Moonlight", 2016), new("La La Land", 2016), new("Hidden Figures", 2016),
        new("Parasite", 2019, "기생충"), new("1917", 2019), new("Little Women", 2019), new("Marriage Story", 2019),
        new("Oppenheimer", 2023), new("Barbie", 2023), new("Past Lives", 2023), new("Poor Things", 2023),
        new("Anatomy of a Fall", 2023, "Anatomie d'une chute"), new("The Holdovers", 2023),
        new("Killers of the Flower Moon", 2023), new("The Zone of Interest", 2023),
        new("The Godfather", 1972), new("The Godfather Part II", 1974, "The Godfather: Part II"),
        new("One Flew Over the Cuckoo's Nest", 1975), new("Taxi Driver", 1976), new("Rocky", 1976),
        new("Star Wars", 1977), new("Apocalypse Now", 1979), new("Raging Bull", 1980),
        new("E.T. the Extra-Terrestrial", 1982), new("Amadeus", 1984), new("The Color Purple", 1985),
        new("Goodfellas", 1990), new("The Silence of the Lambs", 1991), new("Schindler's List", 1993),
        new("Fargo", 1996), new("Titanic", 1997), new("Saving Private Ryan", 1998), new("The Green Mile", 1999),
        new("Gladiator", 2000), new("The Pianist", 2002), new("The Lord of the Rings: The Return of the King", 2003),
        new("Brokeback Mountain", 2005), new("The Departed", 2006), new("No Country for Old Men", 2007),
        new("The Social Network", 2010), new("Whiplash", 2014), new("Mad Max: Fury Road", 2015),
        new("Everything Everywhere All at Once", 2022)
    ];

    internal static IReadOnlyList<Film> Historical { get; } =
    [
        .. HistoricalHighlights,
        .. Latest,
        // 2015 ceremony: https://www.oscars.org/oscars/ceremonies/2015
        new("Interstellar", 2014), new("The Grand Budapest Hotel", 2014),
        new("The Imitation Game", 2014), new("The Theory of Everything", 2014), new("Boyhood", 2014),
        // 2025, 2022 and 2018 ceremony records from the Academy.
        new("Anora", 2024), new("The Brutalist", 2024), new("A Complete Unknown", 2024),
        new("Conclave", 2024), new("Dune: Part Two", 2024), new("Emilia Pérez", 2024),
        new("I'm Still Here", 2024, "Ainda Estou Aqui"), new("Nickel Boys", 2024),
        new("The Substance", 2024), new("Wicked", 2024), new("Nosferatu", 2024),
        new("Flow", 2024, "Straume"), new("The Wild Robot", 2024), new("A Real Pain", 2024),
        new("Sing Sing", 2024), new("Alien: Romulus", 2024), new("The Seed of the Sacred Fig", 2024),
        new("CODA", 2021), new("Belfast", 2021), new("Don't Look Up", 2021),
        new("Drive My Car", 2021), new("Dune", 2021), new("King Richard", 2021),
        new("Licorice Pizza", 2021), new("Nightmare Alley", 2021), new("The Power of the Dog", 2021),
        new("West Side Story", 2021), new("The Tragedy of Macbeth", 2021),
        new("The Shape of Water", 2017), new("Dunkirk", 2017), new("Get Out", 2017),
        new("Lady Bird", 2017), new("Three Billboards Outside Ebbing, Missouri", 2017)
    ];

    internal static int ReleaseYear(MediaSummary film) =>
        film.ReleaseDate is { Length: >= 4 } date && int.TryParse(date.AsSpan(0, 4), out var year) ? year : 0;

    internal static bool TitleContains(MediaSummary film, string query)
    {
        var term = Normalize(query);
        return Normalize(film.DisplayTitle).Contains(term, StringComparison.Ordinal) ||
            Normalize(film.OriginalTitle).Contains(term, StringComparison.Ordinal);
    }

    internal static MediaSummary[] ByVote(IEnumerable<MediaSummary> films) =>
        films.OrderByDescending(film => film.VoteAverage)
            .ThenBy(film => film.DisplayTitle, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(film => film.Id).ToArray();

    internal static async Task<MediaSummary[]> ResolveAsync(ITmdbClient tmdb, IReadOnlyList<Film> films,
        string language, CancellationToken ct)
    {
        using var slots = new SemaphoreSlim(4);
        var results = await Task.WhenAll(films.Select(ResolveFilmAsync));
        return results.OfType<MediaSummary>().DistinctBy(movie => movie.Id).ToArray();

        async Task<MediaSummary?> ResolveFilmAsync(Film film)
        {
            await slots.WaitAsync(ct);
            try
            {
                foreach (var title in new[] { film.Title, film.AlternateTitle }.OfType<string>())
                {
                    var query = $"query={Uri.EscapeDataString(title)}&year={film.ReleaseYear}&include_adult=false";
                    var localized = await tmdb.GetListAsync("search/movie", query + "&language=" + Uri.EscapeDataString(language), ct);
                    var match = MatchFilm(film, localized.Results);
                    if (match is not null) return match;

                    if (string.Equals(language, "en-US", StringComparison.OrdinalIgnoreCase)) continue;
                    var english = await tmdb.GetListAsync("search/movie", query + "&language=en-US", ct);
                    match = MatchFilm(film, english.Results);
                    if (match is not null)
                        return localized.Results.FirstOrDefault(movie => movie.Id == match.Id) ?? match;
                }
                return null;
            }
            finally { slots.Release(); }
        }
    }

    internal static MediaSummary? MatchFilm(Film film, IEnumerable<MediaSummary> results)
    {
        var titles = new[] { Normalize(film.Title), Normalize(film.AlternateTitle) };
        var matches = results.Where(movie => !movie.Adult && movie.Id > 0 &&
            movie.ReleaseDate is { Length: >= 4 } date && date.AsSpan(0, 4).SequenceEqual(film.ReleaseYear.ToString(CultureInfo.InvariantCulture)) &&
            (Matches(movie.Title) || Matches(movie.OriginalTitle))).DistinctBy(movie => movie.Id).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;

        bool Matches(string? title) => title is { Length: > 0 } && titles.Contains(Normalize(title));
    }

    private static string Normalize(string? title) => title is null ? "" :
        string.Concat(title.Normalize(NormalizationForm.FormD).Where(char.IsLetterOrDigit)).ToUpperInvariant();
}
