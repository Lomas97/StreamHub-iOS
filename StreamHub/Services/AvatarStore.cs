using Microsoft.AspNetCore.Components.Forms;

namespace StreamHub.Services;

public class AvatarStore(string dataDir)
{
    public const long MaxBytes = 2 * 1024 * 1024;
    private static readonly string[] Allowed = [".png", ".jpg", ".jpeg", ".webp"];

    public string Folder { get; } = Directory.CreateDirectory(Path.Combine(dataDir, "Avatares")).FullName;

    public static string? Url(string? file) => string.IsNullOrEmpty(file) ? null : "/avatares/" + file;

    internal async Task<SyncAvatar?> ReadForSyncAsync(string? file, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(file)) return new(null);
        if (Path.GetFileName(file) != file) return null;
        var type = Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "jpeg",
            ".png" => "png",
            ".webp" => "webp",
            _ => null
        };
        if (type is null) return null;
        try
        {
            await using var input = File.OpenRead(Path.Combine(Folder, file));
            if (input.Length <= 0 || input.Length > SyncAvatar.MaxBytes) return null;
            var bytes = new byte[(int)input.Length];
            await input.ReadExactlyAsync(bytes, ct);
            var avatar = new SyncAvatar($"data:image/{type};base64,{Convert.ToBase64String(bytes)}");
            return avatar.Valid ? avatar : null;
        }
        catch (IOException) { return null; }
    }

    internal async Task<string?> SaveForSyncAsync(SyncAvatar avatar, CancellationToken ct)
    {
        if (avatar.Photo is null) return null;
        if (!avatar.TryRead(out var bytes, out var extension)) throw new InvalidDataException("Avatar inválido.");
        var name = Guid.NewGuid().ToString("N") + extension;
        var path = Path.Combine(Folder, name);
        var staging = path + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(staging, bytes, ct);
            File.Move(staging, path);
            return name;
        }
        finally
        {
            if (File.Exists(staging)) File.Delete(staging);
        }
    }

    public async Task<string> SaveAsync(IBrowserFile file, CancellationToken ct = default)
    {
        var ext = Path.GetExtension(file.Name).ToLowerInvariant();
        if (!Allowed.Contains(ext)) throw new InvalidOperationException("Formato no válido (usa PNG, JPG o WEBP).");
        var name = Guid.NewGuid().ToString("N") + ext;
        await using var input = file.OpenReadStream(MaxBytes, ct);
        await using var output = File.Create(Path.Combine(Folder, name));
        await input.CopyToAsync(output, ct);
        return name;
    }

    public void Delete(string? file)
    {
        if (string.IsNullOrEmpty(file)) return;
        var path = Path.Combine(Folder, Path.GetFileName(file));
        if (File.Exists(path)) File.Delete(path);
    }
}
