using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreamHub.Services;

internal sealed class LanServer(string configDir, bool friends) : IDisposable
{
    public const string PcRoute = "/vincular-pc";
    private readonly object gate = new();
    private X509Certificate2? certificate;
    private string Marker => Path.Combine(configDir, "lan.enabled");
    private string Sync => Path.Combine(configDir, "streamhub.sync.json");
    private string PcKey => Path.Combine(configDir, "lan.pc.sha256");
    public int Port { get; } = friends ? LanPairingCode.FriendsPort : LanPairingCode.PersonalPort;
    public bool Enabled => File.Exists(Marker);
    public bool Listening { get; private set; }
    public string Fingerprint => GetCertificate().GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant();

    public IReadOnlyList<string> Addresses => NetworkInterface.GetAllNetworkInterfaces()
        .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up &&
            adapter.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet &&
            adapter.GetIPProperties().GatewayAddresses.Any(gateway => LanPairingCode.IsPrivate(gateway.Address)))
        .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
        .Where(info => LanPairingCode.IsPrivate(info.Address))
        .Select(info => $"https://{info.Address}:{Port}/").Distinct().Order().ToArray();

    public void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            GetCertificate();
            using var marker = File.Open(Marker, FileMode.OpenOrCreate, FileAccess.Write);
        }
        else File.Delete(Marker);
    }

    public void Configure(WebApplicationBuilder builder)
    {
        if (!Enabled) return;
        var url = builder.Configuration["urls"] ?? "http://localhost:5000";
        builder.WebHost.UseUrls(url.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Append($"https://0.0.0.0:{Port}").ToArray());
        builder.WebHost.ConfigureKestrel(options => options.ConfigureHttpsDefaults(https =>
            https.ServerCertificate = GetCertificate()));
        Listening = true;
    }

    private X509Certificate2 GetCertificate()
    {
        lock (gate)
        {
            if (certificate is not null) return certificate;
            var path = Path.Combine(configDir, "streamhub-lan.pfx");
            if (!File.Exists(path))
            {
                using var key = RSA.Create(2048);
                var request = new CertificateRequest("CN=StreamHub LAN", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
                request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
                using var identity = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(8));
                using var file = OpenPrivateFile(path);
                var data = identity.Export(X509ContentType.Pfx);
                try { file.Write(data); }
                finally { CryptographicOperations.ZeroMemory(data); }
            }
            // Windows Schannel needs to access the private key outside this process.
            var flags = OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet;
            return certificate = X509CertificateLoader.LoadPkcs12FromFile(path, null, flags);
        }
    }

    private static FileStream OpenPrivateFile(string path)
    {
        if (!OperatingSystem.IsWindows())
            return new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            });
        using var current = System.Security.Principal.WindowsIdentity.GetCurrent();
        var acl = new System.Security.AccessControl.FileSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new(current.User!, System.Security.AccessControl.FileSystemRights.FullControl,
            System.Security.AccessControl.AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.CreateNew, System.Security.AccessControl.FileSystemRights.FullControl,
            FileShare.None, 4096, FileOptions.None, acl);
    }

    public string NewMobileCode(string address, string profile)
    {
        var origin = RequireAddress(address);
        var credential = LibrarySyncPairing.Issue(Sync, profile);
        return new LanPairingCode(origin, Fingerprint, credential).ToString();
    }

    public string NewPcCode(string address)
    {
        var origin = RequireAddress(address);
        var key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        lock (gate)
        {
            var previous = File.Exists(PcKey) ? File.ReadAllLines(PcKey) : [];
            File.WriteAllLines(PcKey + ".new", previous.Where(item => LanPairingCode.IsHex(item, 64)).TakeLast(31).Append(Hash(key)));
            File.Move(PcKey + ".new", PcKey, overwrite: true);
        }
        return new LanPairingCode(origin, Fingerprint, key).ToString();
    }

    private Uri RequireAddress(string address) =>
        Enabled && Addresses.Contains(address) && LanPairingCode.Origin(address) is { } origin
            ? origin : throw new InvalidOperationException("Activa el servidor y selecciona su dirección en la red doméstica.");

    internal bool AllowsRequest(HttpContext context)
    {
        var request = context.Request;
        return Enabled && context.Connection.LocalPort == Port && request.IsHttps &&
            context.Connection.RemoteIpAddress is { } remote && LanPairingCode.IsPrivate(remote) &&
            context.Connection.LocalIpAddress is { } local &&
            IPAddress.TryParse(request.Host.Host, out var host) && host.Equals(local.IsIPv4MappedToIPv6 ? local.MapToIPv4() : local) &&
            request.Host.Port == Port &&
            (!request.Headers.TryGetValue("Origin", out var origin) || origin.ToString() == $"https://{request.Host}");
    }

    internal bool IsPaired(HttpContext context) => ValidPcKey(context.Request.Cookies[LanPairingCode.PcCookie]);

    private bool ValidPcKey(string? key)
    {
        if (key is null || !LanPairingCode.IsHex(key, 64)) return false;
        lock (gate)
        {
            if (!File.Exists(PcKey)) return false;
            var presented = Convert.FromHexString(Hash(key));
            return File.ReadLines(PcKey).Any(expected => LanPairingCode.IsHex(expected, 64) &&
                CryptographicOperations.FixedTimeEquals(Convert.FromHexString(expected), presented));
        }
    }

    public async Task<IResult> SignInAsync(HttpContext context)
    {
        if (!AllowsRequest(context)) return Results.NotFound();
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.HasFormContentType || context.Request.ContentLength is not (>= 1 and <= 256))
            return Results.BadRequest();
        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        var key = form["code"].ToString();
        if (!ValidPcKey(key)) return Results.Unauthorized();
        context.Response.Cookies.Append(LanPairingCode.PcCookie, key, new CookieOptions
            { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = TimeSpan.FromDays(365) });
        return Results.Content("""
            <!doctype html><html lang="es"><meta charset="utf-8"><meta http-equiv="refresh" content="0;url=/">
            <title>StreamHub</title><a href="/">Abrir StreamHub</a></html>
            """, "text/html; charset=utf-8");
    }

    private static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(key)));
    public void Dispose() => certificate?.Dispose();
}
