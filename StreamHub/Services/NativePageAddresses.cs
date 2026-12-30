using System.IO;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace StreamHub.Services;

internal static class NativePageAddresses
{
    internal const string MisCaricaturasId = "miscaricaturas";

    /// <summary>Lo único que abre el visor del PC para MisCaricaturas: su reproductor «https://byse…/e/código».</summary>
    internal static bool IsMisCaricaturasPlayer(Uri uri) =>
        uri is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0, Query.Length: 0 } &&
        Regex.IsMatch(uri.IdnHost + uri.AbsolutePath, @"\Abyse[a-z0-9]{0,30}\.[a-z]{2,10}/e/[A-Za-z0-9]{6,40}\z");

    internal static bool IsHDFullPlayer(Uri uri) =>
        uri is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0 } &&
        (uri.IdnHost switch
        {
            "hqq.tv" => uri.AbsolutePath == "/player/embed_player.php" &&
                Regex.IsMatch(uri.Query, @"\A\?vid=[A-Za-z0-9_-]{1,256}&autoplay=no\z"),
            "vidmoly.biz" or "vidmoly.to" or "powwideo.org" or "powvideo.org" or "streamplay.to" =>
                uri.Query.Length == 0 && Regex.IsMatch(uri.AbsolutePath, @"\A/embed-[A-Za-z0-9_-]{1,275}\.html\z"),
            "mixdrop.bz" or "streamtape.com" =>
                uri.Query.Length == 0 && Regex.IsMatch(uri.AbsolutePath, @"\A/e/[A-Za-z0-9_-]{1,256}\z"),
            _ => false
        });

    // vidmoly.biz está bloqueado en los DNS de las operadoras españolas (iPhone: NSURLErrorDomain -1003);
    // el mismo reproductor responde en vidmoly.to. Solo en el móvil: en el PC vidmoly.to contesta HTTP 429
    // («demasiadas peticiones») y vidmoly.biz carga bien (el PC además lo resuelve con DNS seguro si hace falta).
    internal static Uri? ReachableHDFullPlayer(Uri? uri) =>
        uri is { IsAbsoluteUri: true, IdnHost: "vidmoly.biz" } && (OperatingSystem.IsIOS() || OperatingSystem.IsAndroid())
            ? new UriBuilder(uri) { Host = "vidmoly.to" }.Uri : uri;

    internal const string VivariumId = "vivarium-pagina";
    internal const string SoloLatinoId = "sololatino-pagina";
    internal const string SoloLatinoHost = "sololatino.net";
    internal const string CuevanaId = "cuevana-pagina";
    internal const string CuevanaHost = "cuevana3q.pro";
    internal static readonly CuevanaDomainCache CuevanaDomains = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StreamHub", "cuevana-host.txt"));

    internal static Uri? Vivarium(int id, string? title, string? originalTitle, int? season, int? episode)
    {
        var slug = season is not null && id == 214582 ? "the-devils-plan" : Slug(originalTitle);
        if (slug.Length == 0) slug = Slug(title);
        if (id <= 0 || slug.Length == 0) return null;
        if (season is null && episode is null)
            return ProviderDomains.Map(new(FormattableString.Invariant($"https://vivarium.st/m/{slug}-{id}?w=1")));
        return season is >= 0 && episode is > 0
            ? ProviderDomains.Map(new Uri(FormattableString.Invariant($"https://vivarium.st/s/{slug}-{id}?w=1&s={season}&e={episode}"))) : null;
    }

    /// <summary>Ficha de SoloLatino: las series se publican por título y temporada («/serie/south-park/temporada-29/episodio-1»).</summary>
    internal static Uri? SoloLatino(string? title, int? season, int? episode)
    {
        var slug = Slug(title);
        if (slug.Length == 0) return null;
        if (season is null && episode is null) return ProviderDomains.Map(new($"https://{SoloLatinoHost}/pelicula/{slug}"));
        return season is >= 0 && episode is > 0
            ? ProviderDomains.Map(new Uri(FormattableString.Invariant($"https://{SoloLatinoHost}/serie/{slug}/temporada-{season}/episodio-{episode}"))) : null;
    }

    internal static bool IsSoloLatinoPage(Uri uri, bool movie, int? season = null, int? episode = null) =>
        uri is { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Query.Length: 0, Fragment.Length: 0 } &&
        ProviderDomains.Canonical(uri.IdnHost) == SoloLatinoHost && (movie
            ? Regex.IsMatch(uri.AbsolutePath, @"^/pelicula/[a-z0-9-]+$")
            : Regex.Match(uri.AbsolutePath, @"^/serie/[a-z0-9-]+/temporada-(?<s>\d+)/episodio-(?<e>[1-9]\d*)$") is { Success: true } m &&
                (season is null || m.Groups["s"].Value == season.ToString()) && (episode is null || m.Groups["e"].Value == episode.ToString()));

    internal static bool IsCuevana(Uri uri) => CuevanaDomains.Accepts(uri);

    internal const string MiraDeTodoId = "miradetodo-pagina";
    internal const string MiraDeTodoHost = "miradetodo.lol";

    /// <summary>
    /// MiraDeTodo añade a muchas fichas un sufijo al azar («/pelicula/conclave-zyqv/»): se abre su búsqueda y el visor salta a la ficha
    /// cuyo nombre coincide con alguno de los títulos (el capítulo es «/episodio/{serie}-{T}x{E}/»).
    /// </summary>
    internal static Uri? MiraDeTodo(IEnumerable<string?> titles, int? season, int? episode)
    {
        var slugs = titles.Select(Slug).Where(slug => slug.Length > 0).Distinct().Take(3).ToArray();
        if (slugs.Length == 0) return null;
        var target = season is null && episode is null ? "pelicula" :
            season is >= 0 && episode is > 0 ? FormattableString.Invariant($"serie.{season}.{episode}") : null;
        return target is null ? null :
            new Uri($"https://{MiraDeTodoHost}/busqueda/{slugs[0].Replace("-", "%20", StringComparison.Ordinal)}#streamhub={target}.{string.Join('~', slugs)}");
    }

    internal static bool IsMiraDeTodoSearch(Uri uri, bool movie, string? season, string? episode) =>
        uri is { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Query.Length: 0 } && uri.IdnHost == MiraDeTodoHost &&
        Regex.IsMatch(uri.AbsolutePath, @"^/busqueda/[a-z0-9]+(?:%20[a-z0-9]+)*$") &&
        Regex.Match(uri.Fragment, @"^#streamhub=(?:pelicula|serie\.(?<s>\d+)\.(?<e>[1-9]\d*))\.[a-z0-9-]+(?:~[a-z0-9-]+)*$") is { Success: true } match &&
        (movie ? !match.Groups["s"].Success : match.Groups["s"].Value == season && match.Groups["e"].Value == episode);

    internal static bool IsMiraDeTodoPlayerPage(Uri? uri) =>
        uri is { Scheme: "https" } && uri.IdnHost == MiraDeTodoHost &&
        Regex.IsMatch(uri.AbsolutePath, @"^/(?:pelicula/[a-z0-9-]+|episodio/[a-z0-9-]+-\d+x\d+)/?$");

    internal const string VerPeliculasId = "verpeliculas-pagina";
    internal const string VerPeliculasHost = "verpeliculasonline.net";

    /// <summary>
    /// VerPeliculasOnline (solo películas, tras Cloudflare): se abre su búsqueda y el visor salta a la ficha cuyo nombre (o
    /// cartel de TMDb) y año coinciden; allí pulsa el idioma pedido: «es» (Español), «lat» (Latino) o «sub» (Subtitulada).
    /// </summary>
    internal static Uri? VerPeliculas(IEnumerable<string?> titles, string? year, string? poster, string language)
    {
        var slugs = titles.Select(Slug).Where(slug => slug.Length > 0).Distinct().Take(4).ToArray();
        if (slugs.Length == 0 || language is not ("es" or "lat" or "sub")) return null;
        var release = int.TryParse(year, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1900 and <= 2100
            ? number.ToString(CultureInfo.InvariantCulture) : "0";
        var image = poster is { Length: > 0 } && Regex.Match(poster, @"^/?([A-Za-z0-9]{10,64})\.(?:jpg|png)$") is { Success: true } found
            ? found.Groups[1].Value : "0";
        return new Uri($"https://{VerPeliculasHost}/search/{slugs[0].Replace("-", "%20", StringComparison.Ordinal)}/" +
            $"#streamhub={language}.{release}.{image}.{string.Join('~', slugs)}");
    }

    internal static bool IsVerPeliculasSearch(Uri uri) =>
        uri is { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Query.Length: 0 } && uri.IdnHost == VerPeliculasHost &&
        Regex.IsMatch(uri.AbsolutePath, @"^/search/[a-z0-9]+(?:%20[a-z0-9]+)*/$") &&
        Regex.IsMatch(uri.Fragment, @"^#streamhub=(?:es|lat|sub)\.\d{1,4}\.[A-Za-z0-9]{1,64}\.[a-z0-9-]+(?:~[a-z0-9-]+)*$");

    internal static bool IsVerPeliculasPlayerPage(Uri? uri) =>
        uri is { Scheme: "https" } && uri.IdnHost == VerPeliculasHost && Regex.IsMatch(uri.AbsolutePath, @"^/pelicula/[a-z0-9-]+/?$");

    private static string Slug(string? title)
    {
        if (title is not { Length: > 0 and <= 300 }) return "";
        var letters = string.Concat(title.Normalize(NormalizationForm.FormD)
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark));
        return Regex.Replace(letters.ToLowerInvariant().Replace("'", "").Replace("’", ""), "[^a-z0-9]+", "-").Trim('-');
    }
}

internal sealed class CuevanaDomainCache(string file)
{
    private readonly object gate = new();
    private string? current;
    internal string Current
    {
        get { lock (gate) return current ??= Read(); }
    }

    private static bool ValidHost(string host) =>
        Regex.IsMatch(host, @"\Acuevana3[a-z]\.pro\z", RegexOptions.CultureInvariant);

    internal static bool IsCandidate(Uri uri) => uri is
        { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0 } &&
        ValidHost(uri.IdnHost);

    internal bool Accepts(Uri uri)
    {
        if (!IsCandidate(uri)) return false;
        lock (gate)
        {
            if (uri.IdnHost == NativePageAddresses.CuevanaHost || uri.IdnHost == Current) return true;
            // Big Picture and its local server run in separate processes.
            if (uri.IdnHost != Read()) return false;
            current = uri.IdnHost;
            return true;
        }
    }

    private string Read()
    {
        try
        {
            if (File.Exists(file) && new FileInfo(file).Length <= 64)
            {
                var value = File.ReadAllText(file).Trim();
                if (ValidHost(value)) return value;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Trace.TraceWarning("Cuevana: caché inaccesible ({0}).", ex.GetType().Name); }
        return NativePageAddresses.CuevanaHost;
    }

    internal void Remember(string host)
    {
        if (!ValidHost(host)) throw new ArgumentException("Dominio no permitido.", nameof(host));
        lock (gate)
        {
            current = host;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var temporary = file + "." + Guid.NewGuid().ToString("N");
                File.WriteAllText(temporary, host);
                File.Move(temporary, file, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { System.Diagnostics.Trace.TraceWarning("Cuevana: dominio solo en memoria ({0}).", ex.GetType().Name); }
        }
    }
}
