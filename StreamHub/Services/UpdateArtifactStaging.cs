namespace StreamHub.Services;

using System.IO;

public sealed class UpdateArtifactStaging(string cacheDirectory)
{
    private readonly string directory = Path.Combine(cacheDirectory, "verified-updates");

    public async Task<string?> FindApkAsync(UpdateRelease release, CancellationToken cancellationToken = default)
    {
        var path = ApkPath(release);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await using var file = File.OpenRead(path);
            return await UpdateArtifactVerifier.VerifyAsync(file, release.Bytes, release.Sha256, cancellationToken)
                ? path : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    public Task<string> StageApkAsync(Stream input, UpdateRelease release, CancellationToken cancellationToken = default) =>
        StageAsync(input, release, ApkPath(release), cancellationToken);

    public Task<string> StageWindowsAsync(Stream input, UpdateRelease release, CancellationToken cancellationToken = default)
    {
        var extension = release.Channel switch
        {
            "stable" => ".exe",
            "portable" => ".zip",
            _ => throw new InvalidDataException("Canal de Windows desconocido.")
        };
        if (release.Platform != "windows") throw new InvalidDataException("El archivo no corresponde a Windows.");
        return StageAsync(input, release, ArtifactPath(release, extension), cancellationToken);
    }

    private async Task<string> StageAsync(Stream input, UpdateRelease release, string destination,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.part");
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous))
            {
                if (!await UpdateArtifactVerifier.CheckAsync(input, file, release.Bytes, release.Sha256, cancellationToken))
                    throw new InvalidDataException("El archivo no coincide con el tamaño o SHA-256 publicados.");
                await file.FlushAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
            return destination;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private string ApkPath(UpdateRelease release)
    {
        if (release.Platform != "android")
            throw new InvalidDataException("La publicación no identifica un APK válido.");
        return ArtifactPath(release, ".apk");
    }

    private string ArtifactPath(UpdateRelease release, string extension)
    {
        if (release.Bytes <= 0 || release.Sha256 is not { Length: 64 } || !release.Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("El manifiesto no identifica un archivo válido.");
        return Path.Combine(directory, release.Sha256.ToLowerInvariant() + extension);
    }
}
