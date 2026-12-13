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
        ["vidmoly.biz"] = "/embed-"
    };

    public bool Enabled { get; set; } = true;
}
