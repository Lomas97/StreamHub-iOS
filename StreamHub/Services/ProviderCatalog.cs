using StreamHub.Models;

namespace StreamHub.Services;

public static class ProviderCatalog
{
    public static readonly IReadOnlyList<PlatformInfo> All =
    [
        new("netflix", 8, "Netflix", "/rK1KljqmbvO9HQa1PBFLILWah72.png"),
        new("crunchyroll", AnimeCatalog.CrunchyrollId, AnimeCatalog.CrunchyrollName, AnimeCatalog.CrunchyrollLogo),
        new("prime", 119, "Prime Video", "/gMZdpavHmxFNnLpMHwVxfqeux2g.png"),
        new("max", 1899, "Max", "/skypuy7SXuugIQeYg0IglmzoKaS.png"),
        new("disney", 337, "Disney+", "/5eZ872CghnHFLB1j8grszbrx0dx.png"),
        new("apple", 350, "Apple TV+", "/qdEGArH3lKfFnAtYXMkSYk5wxuG.png"),
        new("movistar", 149, "Movistar Plus+", "/kxUmV9TCZHfukpVOMuN90Jibbnm.png"),
        new("shudder", ShudderId, "Shudder", "/58O6yqUFM6qoOiBNAddJs7xNKc.png")
    ];

    internal const int ShudderId = 99;

    // Shudder solo se vende en algunos países. Fuera de ellos se muestra su catálogo de Estados Unidos.
    internal static string RegionFor(int providerId, string region) =>
        providerId == ShudderId && region is not ("US" or "GB" or "CA" or "AU" or "IE" or "NZ") ? "US" : region;

    public static readonly IReadOnlyList<(int Id, string Name)> MovieGenres =
    [
        (28, "Acción"), (12, "Aventura"), (16, "Animación"), (35, "Comedia"), (80, "Crimen"),
        (99, "Documental"), (18, "Drama"), (10751, "Familia"), (14, "Fantasía"), (36, "Historia"),
        (27, "Terror"), (10402, "Música"), (9648, "Misterio"), (10749, "Romance"),
        (878, "Ciencia ficción"), (53, "Suspense"), (10752, "Bélica"), (37, "Western")
    ];

    public static readonly IReadOnlyList<(string Code, string Name)> Regions =
    [
        ("ES", "España"), ("MX", "México"), ("AR", "Argentina"), ("CO", "Colombia"),
        ("US", "Estados Unidos"), ("GB", "Reino Unido"), ("FR", "Francia"), ("DE", "Alemania"),
        ("IT", "Italia"), ("PT", "Portugal")
    ];

    public static readonly IReadOnlyList<(string Code, string Name)> Languages =
    [
        ("es-ES", "Español (España)"), ("es-MX", "Español (México)"), ("en-US", "English (US)"),
        ("fr-FR", "Français"), ("de-DE", "Deutsch"), ("it-IT", "Italiano"), ("pt-PT", "Português")
    ];

    public static int TvGenre(int movieGenre) => movieGenre switch
    {
        28 or 12 => 10759,
        14 or 878 => 10765,
        10752 => 10768,
        _ => movieGenre
    };
}
