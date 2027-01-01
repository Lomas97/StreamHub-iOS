namespace StreamHub.Services;

public sealed class HDFullOptions
{
    public const string SectionName = "HDFull";

    /// <summary>Dominio de HDFull que se desea utilizar. Puede cambiar sin recompilar.</summary>
    public string BaseUrl { get; set; } = "https://hdfull.today/";
    // Clave: nombre de host HTTPS exacto. Valor: prefijo de la ruta de inserción.
    public Dictionary<string, string> EmbedProviders { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["powvideo.org"] = "/embed-",
        ["powwideo.org"] = "/embed-",
        ["hqq.tv"] = "/player/embed_player.php",
        ["streamplay.to"] = "/embed-",
        ["streamtape.com"] = "/e/",
        ["mixdrop.bz"] = "/e/",
        ["vidmoly.biz"] = "/embed-",
        ["vidmoly.to"] = "/embed-"
    };

    internal string? DefaultUsername { get; private set; }
    internal string? DefaultPassword { get; private set; }
    internal bool HasDefaultAccount => !string.IsNullOrWhiteSpace(DefaultUsername) && !string.IsNullOrEmpty(DefaultPassword);

    public void LoadDefaultAccount(string? installedFile = null)
    {
        using var stream = installedFile is not null && File.Exists(installedFile)
            ? File.OpenRead(installedFile)
            : typeof(HDFullOptions).Assembly.GetManifestResourceStream("StreamHub.HDFull.DefaultAccount");
        if (stream is null) return;
        using var json = System.Text.Json.JsonDocument.Parse(stream);
        DefaultUsername = json.RootElement.GetProperty("username").GetString();
        DefaultPassword = json.RootElement.GetProperty("password").GetString();
    }

    public bool Enabled { get; set; } = true;
}
