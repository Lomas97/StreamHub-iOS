using System.Buffers;
using System.Security.Cryptography;
using System.IO;

namespace StreamHub.Services;

public static class UpdateArtifactVerifier
{
    public static Task<bool> VerifyAsync(Stream artifact, long expectedBytes, string sha256,
        CancellationToken cancellationToken = default) =>
        CheckAsync(artifact, null, expectedBytes, sha256, cancellationToken);

    internal static async Task<bool> CheckAsync(Stream artifact, Stream? copy, long expectedBytes, string sha256,
        CancellationToken cancellationToken)
    {
        if (expectedBytes <= 0 || sha256 is not { Length: 64 } || !sha256.All(Uri.IsHexDigit)) return false;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            long total = 0;
            while (true)
            {
                var read = await artifact.ReadAsync(buffer.AsMemory(), cancellationToken);
                if (read == 0) break;
                if (read > expectedBytes - total) return false;
                total += read;
                hash.AppendData(buffer.AsSpan(0, read));
                if (copy is not null) await copy.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
            return total == expectedBytes &&
                CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(sha256));
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
