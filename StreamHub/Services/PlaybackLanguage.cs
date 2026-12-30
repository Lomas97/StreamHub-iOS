using System.Globalization;

namespace StreamHub.Services;

internal static class PlaybackLanguage
{
    internal static bool IsSpanish(string? original) =>
        string.Equals(original?.Split('-', 2)[0], "es", StringComparison.OrdinalIgnoreCase);

    internal static string Default(string? original) => IsSpanish(original) ? "es-ES" : "en-US";
    internal static bool IsPreference(string? value) => value is "es-ES" or "en-US" or "es-MX";

    internal static bool HasVersionAudio(PlaybackSource source) =>
        source.FromCuevana ? IsPreference(source.LanguageCode) :
        // LaMovie, Gnula, SoloLatino y VerPeliculasOnline publican el idioma de cada servidor: salen bajo Latino, Castellano o VOSE.
        source.SourceId is "lamovie" or NativePageAddresses.MisCaricaturasId or "entrepeliculasyseries" or "gnula" or "reypelis" or
            NativePageAddresses.SoloLatinoId or NativePageAddresses.VerPeliculasId ? IsPreference(source.LanguageCode) :
        (source.SourceId == "hdfull" || source.Mode == PlaybackMode.Direct) &&
        (IsPreference(source.LanguageCode) || HDFullPlaybackSelection.Classify(source.Audio, source.Subtitles) is not null);

    internal static bool PreferVersionAudio(string? language) => language is "es-ES" or "es-MX";

    internal static string OriginalLabel(string? original) => original?.ToLowerInvariant() switch
    {
        "es" or "es-es" => "Español",
        "en" => "Inglés",
        "ko" => "Coreano",
        "ja" => "Japonés",
        "th" => "Tailandés",
        "zh" => "Chino",
        "fr" => "Francés",
        "it" => "Italiano",
        "de" => "Alemán",
        "pt" => "Portugués",
        null or "" => "Sin indicar",
        _ => NativeName(original)
    };

    private static string NativeName(string original)
    {
        try { return CultureInfo.GetCultureInfo(original).NativeName; }
        catch (CultureNotFoundException) { return "Sin indicar"; }
    }
}
