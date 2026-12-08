using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using StreamHub.Models;

namespace StreamHub.Services;

internal static class HDFullPlaybackSelection
{
    internal static HDFullVersion? Select(IEnumerable<HDFullVersion> versions, string? preference) =>
        Alternatives(versions, preference).FirstOrDefault();

    internal static IReadOnlyList<HDFullVersion> Alternatives(IEnumerable<HDFullVersion> versions, string? preference)
    {
        var selected = preference switch
        {
            "es-MX" => "latino",
            "en-US" => "vose",
            _ => "castellano"
        };

        return versions.Where(version => version.Url is not null &&
                version.Kind is HDFullVersionKind.Direct or HDFullVersionKind.Embed &&
                Matches(version, selected))
            .OrderBy(version => PlaybackPriority(version))
            .ThenByDescending(version => Resolution(version.Quality))
            .DistinctBy(version => version.Url!.AbsoluteUri)
            .Select((version, index) => (Version: version, Index: index))
            .GroupBy(item => item.Version.Url!.IdnHost, StringComparer.OrdinalIgnoreCase)
            .SelectMany(group => group.Select((item, attempt) => (item.Version, item.Index, Attempt: attempt)))
            .OrderByDescending(item => Resolution(item.Version.Quality))
            .ThenBy(item => PlaybackPriority(item.Version))
            .ThenBy(item => item.Attempt)
            .ThenBy(item => item.Index)
            .Select(item => item.Version)
            .ToArray();
    }

    internal static string Label(string? preference) => preference switch
    {
        "es-MX" => "Latino",
        "en-US" => "VOSE",
        _ => "Castellano"
    };

    private static bool Matches(HDFullVersion version, string selected)
    {
        var language = Normalize(version.Language);
        var subtitles = Normalize(version.Subtitles);
        return selected switch
        {
            "latino" => language is "lat" or "latino" or "audio latino" or "es-mx" or "es-419" or "espanol latino",
            "vose" => language is "espsub" or "vose" or "subtitulo espanol" ||
                language is not ("esp" or "es" or "es-es" or "espanol" or "castellano" or "audio espanol" or
                    "lat" or "latino" or "audio latino" or "es-mx" or "es-419" or "espanol latino") &&
                subtitles is "es" or "esp" or "es-es" or "espanol" or "castellano",
            _ => language is "esp" or "es" or "es-es" or "espanol" or "castellano" or "audio espanol"
        };
    }

    private static int PlaybackPriority(HDFullVersion version)
    {
        if (version.Kind == HDFullVersionKind.Direct)
            return 0;

        // Powvideo queda como último recurso dentro del idioma seleccionado.
        return version.Url?.IdnHost switch
        {
            "powvideo.org" or "www.powvideo.org" or "powwideo.org" or "www.powwideo.org" => 3,
            "streamplay.to" or "www.streamplay.to" => 2,
            _ => 1
        };
    }

    internal static int Resolution(string? quality)
    {
        var label = Normalize(quality);
        var pixels = Regex.Match(label, @"(?<!\d)(?:4320|2160|1440|1080|720|576|480|360)(?=[pi]?\b)");
        if (int.TryParse(pixels.Value, out var height))
            return height;

        return label switch
        {
            "8k" => 4320,
            "4k" or "uhd" => 2160,
            "full hd" or "fhd" => 1080,
            "hd" => 720,
            "sd" => 480,
            _ => 0
        };
    }

    private static string Normalize(string? value) => value is null ? "" : string.Concat(value.Trim()
        .Normalize(NormalizationForm.FormD).Where(character =>
            CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)).ToLowerInvariant();
}
