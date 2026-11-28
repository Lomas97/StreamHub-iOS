namespace StreamHub.Services;

public class TmdbOptions
{
    public const string SectionName = "Tmdb";

    public string BaseUrl { get; set; } = "https://api.themoviedb.org/3/";
    public string DefaultLanguage { get; set; } = "es-ES";
    public string DefaultRegion { get; set; } = "ES";

    /// <summary>Bearer token (read access token). Guardar en user-secrets: Tmdb:ApiToken.</summary>
    public string? ApiToken { get; set; }

    public int ConfigurationCacheHours { get; set; } = 24;
    public int ListCacheHours { get; set; } = 1;
    public int DetailCacheHours { get; set; } = 6;
}
