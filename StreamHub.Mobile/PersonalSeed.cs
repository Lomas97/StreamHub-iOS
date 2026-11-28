using System.Security.Cryptography;
using System.Text.Json;

namespace StreamHub.Mobile;

public sealed class PersonalSeed(string? path)
{
    private static ReadOnlySpan<byte> Header => "SHMOBILESEED1"u8;
    private const int MaxSeed = 64 * 1024 * 1024;

    public bool Available => File.Exists(path);

    public async Task<LocalData> ReadAsync(string passphrase)
    {
        if (path is null || new FileInfo(path).Length is > MaxSeed or <= 41)
            throw new InvalidDataException("La copia personal no es válida.");

        var key = Convert.FromHexString(passphrase.Trim());
        try
        {
            if (key.Length != 32) throw new FormatException("La clave de la copia no es válida.");
            var envelope = await File.ReadAllBytesAsync(path);
            return Decode(envelope, key);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static LocalData Decode(ReadOnlySpan<byte> envelope, ReadOnlySpan<byte> key)
    {
        if (envelope.Length <= Header.Length + 28 || !envelope.StartsWith(Header))
            throw new InvalidDataException("Formato de copia desconocido.");
        var nonce = envelope.Slice(Header.Length, 12);
        var tag = envelope.Slice(Header.Length + 12, 16);
        var ciphertext = envelope[(Header.Length + 28)..];
        var plain = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, ciphertext, tag, plain, Header);
            return JsonSerializer.Deserialize<LocalData>(plain, JsonSerializerOptions.Web) ??
                throw new InvalidDataException("La copia personal está vacía.");
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
}
