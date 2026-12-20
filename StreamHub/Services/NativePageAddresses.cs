using System.IO;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace StreamHub.Services;

internal static class NativePageAddresses
{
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
    // el mismo reproductor responde en vidmoly.to.
    internal static Uri? ReachableHDFullPlayer(Uri? uri) =>
        uri is { IsAbsoluteUri: true, IdnHost: "vidmoly.biz" } ? new UriBuilder(uri) { Host = "vidmoly.to" }.Uri : uri;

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

    // Redes de ventanas emergentes que carga la ficha de SoloLatino (se bloquean solo en su visor).
    private static readonly string[] SoloLatinoAdDomains = ["perukekeeks.com", "sebundydis.com", "densenbl.com", "eryngosseamrog.cyou", "bayeddoubter.rest",
        "stanielbriss.com", "ratoonsnaishyeara.cfd", "ceriumsamative.cfd"];

    internal static bool IsSoloLatinoAdHost(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
        SoloLatinoAdDomains.Any(domain => uri.IdnHost == domain || uri.IdnHost.EndsWith("." + domain, StringComparison.Ordinal));

    internal static bool IsSoloLatinoPage(Uri uri, bool movie, int? season = null, int? episode = null) =>
        uri is { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Query.Length: 0, Fragment.Length: 0 } &&
        ProviderDomains.Canonical(uri.IdnHost) == SoloLatinoHost && (movie
            ? Regex.IsMatch(uri.AbsolutePath, @"^/pelicula/[a-z0-9-]+$")
            : Regex.Match(uri.AbsolutePath, @"^/serie/[a-z0-9-]+/temporada-(?<s>\d+)/episodio-(?<e>[1-9]\d*)$") is { Success: true } m &&
                (season is null || m.Groups["s"].Value == season.ToString()) && (episode is null || m.Groups["e"].Value == episode.ToString()));

    internal static bool IsCuevana(Uri uri) => CuevanaDomains.Accepts(uri);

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
