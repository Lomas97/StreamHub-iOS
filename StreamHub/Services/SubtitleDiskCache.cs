using System.Text.Json;

namespace StreamHub.Services;

/// <summary>
/// Subtítulos ya descargados, guardados en el disco 60 días. SubDL (50 descargas al día gratis) y OpenSubtitles (20) se
/// agotaban porque cada vez que se abría una ficha o se cambiaba de servidor se volvían a descargar los mismos.
/// </summary>
internal static class SubtitleDiskCache
{
    // Las pruebas lo cambian por una carpeta propia para no leer ni dejar subtítulos en la de StreamHub.
    internal static string Folder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StreamHub", "Subtitulos");
    private static readonly TimeSpan Life = TimeSpan.FromDays(60);

    private static string PathFor(string key)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..32];
        return Path.Combine(Folder, hash.ToLowerInvariant() + ".json");
    }

    public static IReadOnlyList<SubtitleCue>? Read(string key)
    {
        try
        {
            var file = PathFor(key);
            if (!File.Exists(file) || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > Life) return null;
            var cues = JsonSerializer.Deserialize<SubtitleCue[]>(File.ReadAllText(file));
            return cues is { Length: > 0 } ? cues : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static void Write(string key, IReadOnlyList<SubtitleCue> cues)
    {
        if (cues.Count == 0) return;
        try
        {
            Directory.CreateDirectory(Folder);
            var file = PathFor(key);
            var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(cues));
            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
