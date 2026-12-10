using System.Net;
using System.Net.Sockets;
using System.Net.Http;
using System.IO;
using System.Buffers.Binary;

namespace StreamHub.Services;

internal static class CuevanaHttpTransport
{
    private const string Host = "cuevana3t.pro";

    private static readonly HttpClient SecureDns = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = Timeout.InfiniteTimeSpan };

    internal static HttpMessageHandler Create() => CreateFor(Host, useSecureDns: true);

    internal static HttpMessageHandler CreateFor(string host, bool useSecureDns = false) => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectCallback = (context, ct) => ConnectAsync(host, context, useSecureDns, ct)
    };

    private static async ValueTask<Stream> ConnectAsync(string host, SocketsHttpConnectionContext context, bool useSecureDns, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;
        if (!endpoint.Host.Equals(host, StringComparison.OrdinalIgnoreCase) || endpoint.Port != 443)
            throw new PublicOriginException("El destino está fuera del origen autorizado.");

        var addresses = (await Dns.GetHostAddressesAsync(endpoint.Host, ct)).Where(IsPublic).ToArray();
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
        return host is Host or "koddo.to" or NativePageAddresses.CuevanaHost
            ? ReadPublicDnsFamiliesAsync(type => QuerySecureDnsAsync(host, type, ct), ct)
            : Task.FromResult(Array.Empty<IPAddress>());
    }

    internal static async Task<IPAddress?> ResolveBrowserAddressAsync(string host, CancellationToken ct)
    {
        if (host is not ("koddo.to" or NativePageAddresses.CuevanaHost)) return null;
        var addresses = await QuerySecureDnsAsync(host, 1, ct);
        return addresses.FirstOrDefault(IsPublic);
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

    private static async Task<IPAddress[]> QuerySecureDnsAsync(string host, ushort type, CancellationToken ct)
    {
        // Consulta DNS en formato binario (RFC 8484).
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // El resolutor configurado ha tardado más de cuatro segundos en devolver respuestas válidas para Koddo.
        deadline.CancelAfter(TimeSpan.FromSeconds(host == "koddo.to" ? 7 : 4));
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
        using var response = await SecureDns.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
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
