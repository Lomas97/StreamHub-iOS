using System.Net;
using System.Net.Sockets;
using System.Net.Http;
using System.IO;
using System.Buffers.Binary;

namespace StreamHub.Services;

internal static class CuevanaHttpTransport
{
    private const string Host = "cuevana3t.pro";

    private static readonly HttpClient SecureDnsClient = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        // Nunca por el intermediario local del DNS seguro (que a su vez consulta aquí).
        UseProxy = false
    }) { Timeout = Timeout.InfiniteTimeSpan };

    internal static HttpMessageHandler CreateDirectory() => new SocketsHttpHandler
    {
        UseCookies = false, UseProxy = false, AllowAutoRedirect = true, MaxAutomaticRedirections = 3,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectCallback = (context, token) => context.DnsEndPoint.Host is "www.dominioshdfull.com" or "dominioshdfull.com"
            ? ConnectAsync(context.DnsEndPoint.Host, context, true, token)
            : throw new PublicOriginException("Redirección fuera del directorio HDFull.")
    };

    internal static HttpMessageHandler Create() => new CatalogueHandler(
        new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectCallback = (context, token) => ConnectAsync(context.DnsEndPoint.Host, context, true, token)
        }, NativePageAddresses.CuevanaDomains);

    // One policy for both links and native pages. Only public catalogue GETs can switch origins.
    internal sealed class CatalogueHandler(HttpMessageHandler inner, CuevanaDomainCache cache) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var start = request.RequestUri!;
            if (request.Method != HttpMethod.Get || !cache.Accepts(start))
                throw new HttpRequestException("Origen de Cuevana no autorizado.");

            var initial = cache.Current;
            try { return await FollowAsync(new UriBuilder(start) { Host = initial }.Uri, ct); }
            catch (HttpRequestException) when (initial != NativePageAddresses.CuevanaHost && !ct.IsCancellationRequested)
            {
                return await FollowAsync(new UriBuilder(start) { Host = NativePageAddresses.CuevanaHost }.Uri, ct);
            }
        }

        private async Task<HttpResponseMessage> FollowAsync(Uri uri, CancellationToken ct)
        {
            var seen = new HashSet<Uri>();
            while (seen.Count < 5 && seen.Add(uri))
            {
                using var get = new HttpRequestMessage(HttpMethod.Get, uri);
                var response = await base.SendAsync(get, ct);
                try
                {
                    if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
                    {
                        if (response.IsSuccessStatusCode && uri.IdnHost != cache.Current)
                        {
                            await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, ct);
                            var html = await response.Content.ReadAsStringAsync(ct);
                            if (response.Content.Headers.ContentType?.MediaType != "text/html" ||
                                !html.Contains("Cuevana", StringComparison.OrdinalIgnoreCase) ||
                                !(html.Contains("movie-item") || html.Contains("data-server") ||
                                  html.Contains("Resultados para") || html.Contains("/serie/")))
                                throw new HttpRequestException("El nuevo dominio no devolvió un catálogo reconocible de Cuevana.");
                            cache.Remember(uri.IdnHost);
                        }
                        return response;
                    }
                    if (response.Headers.Location is not { } location ||
                        !Uri.TryCreate(uri, location, out var next) || !CuevanaDomainCache.IsCandidate(next) ||
                        (next.IdnHost != uri.IdnHost && (next.AbsolutePath.TrimEnd('/') != uri.AbsolutePath.TrimEnd('/') ||
                            next.Query != uri.Query)))
                        throw new HttpRequestException("Redirección de Cuevana no permitida.");
                    uri = next;
                }
                catch { response.Dispose(); throw; }
                response.Dispose();
            }
            throw new HttpRequestException("Bucle de redirecciones de Cuevana.");
        }
    }

    internal static HttpMessageHandler CreateFor(string host, bool useSecureDns = false) => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectCallback = (context, ct) => ConnectAsync(host, context, useSecureDns, ct)
    };

    /// <summary>
    /// Conexiones HTTPS al 443 solo a destinos publicos (para el relay de video y la extraccion de incrustados).
    /// Sin cookies, sin proxy y sin redirecciones automaticas salvo que se pidan; cada conexion se valida igualmente.
    /// </summary>
    internal static HttpMessageHandler CreatePublic(bool allowRedirect = false) => new SocketsHttpHandler
    {
        AllowAutoRedirect = allowRedirect,
        MaxAutomaticRedirections = 3,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(8),
        ConnectCallback = (context, ct) => ConnectPublicAsync(context, ct)
    };

    internal static async ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;
        if (endpoint.Port != 443 || Uri.CheckHostName(endpoint.Host) != UriHostNameType.Dns ||
            endpoint.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            endpoint.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            endpoint.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
            !endpoint.Host.Contains('.'))
            throw new PublicOriginException("El destino no es un servidor HTTPS publico permitido.");

        var addresses = SecureDns.Active ? await SecureDns.ConnectableAsync(endpoint.Host, endpoint.Port, ct) : [];
        if (addresses.Length == 0) addresses = await SystemAddressesAsync(endpoint.Host, false, ct);
        if (addresses.Length == 0)
            throw new PublicOriginException("El DNS de StreamHub no devuelve una direccion publica para el destino.");

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(addresses, endpoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal static async Task<IPAddress[]> SystemAddressesAsync(string host, bool allowFallback, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (allowFallback) deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try { return (await Dns.GetHostAddressesAsync(host, deadline.Token)).Where(IsPublic).ToArray(); }
        catch (SocketException) when (allowFallback) { return []; }
        catch (OperationCanceledException) when (allowFallback && !ct.IsCancellationRequested) { return []; }
    }

    internal static async ValueTask<Stream> ConnectAsync(string host, SocketsHttpConnectionContext context, bool useSecureDns, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;
        if (!endpoint.Host.Equals(host, StringComparison.OrdinalIgnoreCase) || endpoint.Port != 443)
            throw new PublicOriginException("El destino está fuera del origen autorizado.");

        // Con el DNS seguro activo (operadora que corta las IP de Cloudflare), primero las direcciones de xdp.es.
        var addresses = SecureDns.Active ? await SecureDns.ConnectableAsync(endpoint.Host, endpoint.Port, ct) : [];
        if (addresses.Length == 0) addresses = await SystemAddressesAsync(endpoint.Host, useSecureDns, ct);
        if (addresses.Length == 0 && useSecureDns)
        {
            try
            {
                addresses = await ResolveSecureAsync(host, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                ex is HttpRequestException or OperationCanceledException or InvalidDataException)
            {
                throw new PublicOriginException($"Windows no devuelve una IP pública para {host} y no se pudo consultar el DNS seguro configurado.");
            }
        }
        if (addresses.Length == 0)
            throw new PublicOriginException($"El DNS de StreamHub no devuelve una dirección pública para {host}.");

        // Se conecta a una IP ya validada. El nombre original sigue usándose para TLS.
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(addresses, endpoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal static Task<IPAddress[]> ResolveSecureAsync(string host, CancellationToken ct)
    {
        return host is Host or "koddo.to" or "www.dominioshdfull.com" or "dominioshdfull.com" or "hdfull.today" or "www3.hdfull.one" ||
            System.Text.RegularExpressions.Regex.IsMatch(host, @"\A(?:cuevana3[a-z]\.pro|(?:www[0-9]*\.)?hdfull\.[a-z]{2,})\z")
            ? ReadPublicDnsFamiliesAsync(type => QuerySecureDnsAsync(host, type, ct), ct)
            : Task.FromResult(Array.Empty<IPAddress>());
    }

    internal static string[] PlayerHosts =>
        ["koddo.to", NativePageAddresses.CuevanaDomains.Current, "powvideo.org", "powwideo.org", "streamplay.to", "straemplay.org", "mxdrop.click", "mxdrop.st", "vidmoly.biz", "vidmoly.to", "flystream.net", "vivarium.st",
         // Bloqueados por el DNS de algunas operadoras (resuelven a ::1): se resuelven con DNS seguro.
         "mapple.fun", "watch.rivestream.app"];

    // Never route a player to an address that cannot authenticate its original HTTPS hostname.
    internal static async Task<IPAddress?> ResolveBrowserAddressAsync(string host, CancellationToken ct, IPAddress? lastGood = null)
    {
        if (!PlayerHosts.Contains(host)) return null;
        var local = await SystemAddressesAsync(host, true, ct);
        if (await FirstTrustedAsync(host, local, ct) is not null) return null;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (attempt == 1 && lastGood is not null && !local.Contains(lastGood) &&
                await FirstTrustedAsync(host, [lastGood], ct) is not null)
                return lastGood;
            try
            {
                var addresses = await QuerySecureDnsAsync(host, 1, ct, attempt == 0 ? 3 : 5);
                if (await FirstTrustedAsync(host, addresses.Except(local), ct) is { } address)
                    return address;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                ex is HttpRequestException or OperationCanceledException or InvalidDataException)
            {
                System.Diagnostics.Trace.TraceWarning("DNS de {0}, intento {1}: {2}", host, attempt + 1, ex.GetType().Name);
            }
        }
        return null;
    }

    internal static async Task<IPAddress?> FirstTrustedAsync(string host, IEnumerable<IPAddress> addresses, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        var token = limit.Token;
        var pending = addresses.Where(IsPublic).Distinct().Take(4).Select(CheckAsync).ToList();
        while (pending.Count > 0)
        {
            var task = await Task.WhenAny(pending);
            pending.Remove(task);
            if (await task is { } valid)
            {
                limit.Cancel();
                return valid;
            }
        }
        return null;

        async Task<IPAddress?> CheckAsync(IPAddress address)
        {
            try
            {
                using var socket = new TcpClient(address.AddressFamily);
                await socket.ConnectAsync(address, 443, token);
                using var tls = new System.Net.Security.SslStream(socket.GetStream());
                await tls.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions
                    { TargetHost = host }, token);
                return address;
            }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or
                System.Security.Authentication.AuthenticationException)
            {
                return null;
            }
        }
    }

    internal static async Task<IPAddress[]> ReadPublicDnsFamiliesAsync(Func<ushort, Task<IPAddress[]>> query, CancellationToken ct)
    {
        async Task<(IPAddress[] Addresses, Exception? Failure)> TryQueryAsync(ushort type)
        {
            try { return (await query(type), null); }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                ex is HttpRequestException or OperationCanceledException or InvalidDataException)
            {
                return ([], ex);
            }
        }

        var responses = await Task.WhenAll(TryQueryAsync(1), TryQueryAsync(28));
        ct.ThrowIfCancellationRequested();
        var addresses = responses.SelectMany(answer => answer.Addresses).Where(IsPublic).Distinct().ToArray();
        if (addresses.Length == 0 && responses.Select(answer => answer.Failure).OfType<Exception>().FirstOrDefault() is { } failure)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        return addresses;
    }

    internal static async Task<IPAddress[]> QuerySecureDnsAsync(string host, ushort type, CancellationToken ct, int? seconds = null)
    {
        // Consulta DNS en formato binario (RFC 8484).
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // El resolutor configurado ha tardado más de cuatro segundos en devolver respuestas válidas para Koddo.
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds ?? (host == "koddo.to" ? 7 : 4)));
        List<byte> question = [0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0];
        foreach (var label in host.Split('.'))
        {
            question.Add((byte)label.Length);
            question.AddRange(System.Text.Encoding.ASCII.GetBytes(label));
        }
        question.AddRange([0, 0, (byte)type, 0, 1]);
        var query = question.ToArray();
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://dns.xdp.es/dns-query");
        request.Headers.Accept.ParseAdd("application/dns-message");
        request.Content = new ByteArrayContent(query);
        request.Content.Headers.ContentType = new("application/dns-message");
        using var response = await SecureDnsClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentType?.MediaType != "application/dns-message")
            throw new InvalidDataException("El DNS seguro devolvió un tipo de contenido inesperado.");
        await response.Content.LoadIntoBufferAsync(65535, deadline.Token);
        return ReadDnsAnswers(await response.Content.ReadAsByteArrayAsync(deadline.Token), query, type);
    }

    internal static IPAddress[] ReadDnsAnswers(byte[] message, byte[] query, ushort type)
    {
        if (message.Length < query.Length || message[0] != query[0] || message[1] != query[1] ||
            (message[2] & 0xfe) != 0x80 || (message[3] & 15) != 0 ||
            message[4] != 0 || message[5] != 1 ||
            !message.AsSpan(12, query.Length - 12).SequenceEqual(query.AsSpan(12)))
            throw new InvalidDataException("Respuesta DNS inválida.");

        var answers = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(6));
        var offset = query.Length;
        var addresses = new List<IPAddress>();
        for (var i = 0; i < answers; i++)
        {
            while (offset < message.Length && message[offset] is > 0 and <= 63)
                offset += 1 + message[offset];
            if (offset >= message.Length || message[offset] != 0 && (message[offset] & 0xc0) != 0xc0)
                throw new InvalidDataException("Nombre DNS inválido.");
            offset += message[offset] == 0 ? 1 : 2;
            if (offset + 10 > message.Length)
                throw new InvalidDataException("Registro DNS truncado.");
            var record = message.AsSpan(offset, 10);
            var size = BinaryPrimitives.ReadUInt16BigEndian(record[8..]);
            offset += 10;
            if (offset + size > message.Length)
                throw new InvalidDataException("Datos DNS truncados.");
            if (BinaryPrimitives.ReadUInt16BigEndian(record) == type &&
                BinaryPrimitives.ReadUInt16BigEndian(record[2..]) == 1 && size == (type == 1 ? 4 : 16))
                addresses.Add(new IPAddress(message.AsSpan(offset, size)));
            offset += size;
        }
        return addresses.ToArray();
    }

    internal static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        var b = ip.GetAddressBytes();
        if (b.Length == 16)
            return (b[0] & 0xe0) == 0x20 &&
                !(b[0] == 0x20 && b[1] == 0x01 && (b[2] < 0x02 || b[2] == 0x0d && b[3] == 0xb8)) &&
                !(b[0] == 0x20 && b[1] == 0x02);

        return b.Length == 4 && b[0] is > 0 and < 224 and not (10 or 127) &&
            !(b[0] == 100 && b[1] is >= 64 and <= 127) &&
            !(b[0] == 169 && b[1] == 254) &&
            !(b[0] == 172 && b[1] is >= 16 and <= 31) &&
            !(b[0] == 192 && (b[1] == 168 || b[1] == 0 && b[2] is 0 or 2)) &&
            !(b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100)) &&
            !(b[0] == 203 && b[1] == 0 && b[2] == 113);
    }

    internal sealed class PublicOriginException(string message) : IOException(message);
}
