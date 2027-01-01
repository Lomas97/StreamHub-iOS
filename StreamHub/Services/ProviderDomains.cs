using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreamHub.Services;

/// <summary>
/// Dominios nuevos de los servidores que se han mudado (framextv.fun → framextv.app). Los aprende <see cref="DomainWatch"/>
/// y se usan solos al crear las direcciones de reproducción, sin publicar una versión nueva. Solo se acepta una mudanza a
/// la misma marca (framextv.* → framextv.*): una redirección a otra web (publicidad, aparcamiento) no cambia nada.
/// El archivo lo comparten el servidor local y Big Picture, que van en procesos distintos.
/// </summary>
internal static class ProviderDomains
{
    // STREAMHUB_PROVIDER_DOMAINS: solo para las pruebas (un archivo propio, sin los cambios aprendidos en este PC).
    private static readonly string File = Environment.GetEnvironmentVariable("STREAMHUB_PROVIDER_DOMAINS") is { Length: > 0 } custom
        ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StreamHub", "provider-domains.json");
    private static readonly object Gate = new();
    private static Dictionary<string, string>? moves;
    private static DateTime loaded;

    private static readonly Regex Host = new(@"\A(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,24}\z", RegexOptions.CultureInvariant);

    /// <summary>Marca del dominio: la etiqueta anterior al dominio de primer nivel («player.vidzee.wtf» → «vidzee»).</summary>
    internal static string? Brand(string host)
    {
        if (!Host.IsMatch(host)) return null;
        var labels = host.Split('.');
        return labels.Length >= 2 ? labels[^2] : null;
    }

    internal static bool SameBrand(string oldHost, string newHost) =>
        !string.Equals(oldHost, newHost, StringComparison.OrdinalIgnoreCase) &&
        Brand(oldHost) is { } brand && brand == Brand(newHost);

    /// <summary>La dirección con el dominio nuevo si su servidor se ha mudado; si no, la misma.</summary>
    internal static Uri Map(Uri address)
    {
        if (!address.IsAbsoluteUri || address.Scheme != Uri.UriSchemeHttps) return address;
        var current = Moves();
        return current.TryGetValue(address.IdnHost, out var target) ? new UriBuilder(address) { Host = target }.Uri : address;
    }

    internal static string MapHost(string host) => Moves().GetValueOrDefault(host, host);

    internal static string? MovedTo(string host) => Moves().GetValueOrDefault(host);

    /// <summary>El dominio original de un dominio nuevo («framextv.app» → «framextv.fun»), para las comprobaciones que
    /// conocen el original.</summary>
    internal static string Canonical(string host) =>
        Moves().FirstOrDefault(pair => string.Equals(pair.Value, host, StringComparison.OrdinalIgnoreCase)).Key ?? host;

    internal static void Remember(string oldHost, string newHost)
    {
        if (!SameBrand(oldHost, newHost)) throw new ArgumentException("La mudanza debe ser a la misma marca.", nameof(newHost));
        Update(current =>
        {
            // Una mudanza en cadena (a → b → c) apunta todo al último dominio.
            foreach (var key in current.Where(pair => pair.Value == oldHost).Select(pair => pair.Key).ToArray())
                current[key] = newHost;
            current[oldHost] = newHost;
            current.Remove(newHost);
        });
    }

    /// <summary>El dominio original vuelve a responder sin redirigir: se deja de usar el nuevo.</summary>
    internal static void Forget(string oldHost) => Update(current => current.Remove(oldHost));

    private static Dictionary<string, string> Moves()
    {
        lock (Gate)
        {
            // Big Picture lee lo que aprende el servidor: se vuelve a leer como mucho cada minuto.
            if (moves is null || DateTime.UtcNow - loaded > TimeSpan.FromMinutes(1)) { moves = Read(); loaded = DateTime.UtcNow; }
            return moves;
        }
    }

    private static Dictionary<string, string> Read()
    {
        try
        {
            if (System.IO.File.Exists(File) && new FileInfo(File).Length <= 64 * 1024)
            {
                var values = JsonSerializer.Deserialize<Dictionary<string, string>>(System.IO.File.ReadAllText(File));
                if (values is not null)
                    return values.Where(pair => SameBrand(pair.Key, pair.Value))
                        .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { System.Diagnostics.Trace.TraceWarning("Dominios de servidores: caché inaccesible ({0}).", ex.GetType().Name); }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    private static void Update(Action<Dictionary<string, string>> change)
    {
        lock (Gate)
        {
            var current = Read();
            change(current);
            moves = current;
            loaded = DateTime.UtcNow;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File)!);
                var temporary = File + "." + Guid.NewGuid().ToString("N");
                System.IO.File.WriteAllText(temporary, JsonSerializer.Serialize(current));
                System.IO.File.Move(temporary, File, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { System.Diagnostics.Trace.TraceWarning("Dominios de servidores: no se pudo guardar ({0}).", ex.GetType().Name); }
        }
    }
}
