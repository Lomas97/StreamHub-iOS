namespace StreamHub.Services;

public class TmdbOptions
{
    public const string SectionName = "Tmdb";

    public string BaseUrl { get; set; } = RemoteServiceEndpoints.TmdbApi;
    public string DefaultLanguage { get; set; } = "es-ES";
    public string DefaultRegion { get; set; } = "ES";

    /// <summary>Bearer token (read access token). Guardar en user-secrets: Tmdb:ApiToken.</summary>
    public string? ApiToken { get; set; }

    /// <summary>El usuario ha puesto su propio token: el compartido no lo sustituye.</summary>
    public bool UseOwnToken { get; set; }

    public int ConfigurationCacheHours { get; set; } = 24;
    public int ListCacheHours { get; set; } = 1;
    public int DetailCacheHours { get; set; } = 6;
}

/// <summary>
/// Token de lectura de TMDB compartido por todas las cuentas. Viene del archivo local
/// %LOCALAPPDATA%\StreamHub-MobileBuild\streamhub-tmdb-default.json (fuera de Git), incrustado al compilar
/// o, en el IPA, copiado junto a la app. Cuando existe sustituye al token de cada instalación.
/// </summary>
public static class TmdbDefaultToken
{
    public const string FileName = "streamhub-tmdb-default.json";
    private const string ResourceName = "StreamHub.Tmdb.DefaultToken";
    private static readonly Lock Gate = new();
    private static string? installedFile;
    private static string? value;
    private static bool loaded;

    /// <summary>Archivo instalado con la app (iOS); tiene prioridad sobre el recurso incrustado.</summary>
    public static void UseFile(string path)
    {
        lock (Gate) { installedFile = path; loaded = false; value = null; }
    }

    public static string? Value
    {
        get
        {
            lock (Gate)
            {
                if (loaded) return value;
                loaded = true;
                try
                {
                    using var stream = installedFile is not null && File.Exists(installedFile)
                        ? File.OpenRead(installedFile)
                        : typeof(TmdbOptions).Assembly.GetManifestResourceStream(ResourceName);
                    if (stream is null) return null;
                    using var json = System.Text.Json.JsonDocument.Parse(stream);
                    var token = json.RootElement.GetProperty("token").GetString()?.Trim();
                    value = token is { Length: > 20 and < 4096 } && !token.Any(char.IsWhiteSpace) ? token : null;
                }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
                {
                    value = null;
                }
                return value;
            }
        }
    }
}
