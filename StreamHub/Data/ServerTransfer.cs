using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Data.Sqlite;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace StreamHub.Data;

internal sealed class ServerTransfer(string dataDirectory, string? workspaceSettings)
{
    public const int UploadLimit = 129 * 1024 * 1024;
    private const string Database = "streamhub-perfiles.db";
    private const string Settings = "Configuracion/streamhub.settings.json";
    private string Pending => Path.Combine(dataDirectory, "TrasladoPendiente");
    private string Status => Path.Combine(dataDirectory, "traslado.estado");
    private readonly SemaphoreSlim gate = new(1);
    private static readonly string[] Migrations = typeof(ApplicationDbContext).Assembly.GetTypes()
        .Where(type => type.IsSubclassOf(typeof(Migration)))
        .Select(type => type.GetCustomAttribute<MigrationAttribute>()?.Id)
        .OfType<string>().Order(StringComparer.Ordinal).ToArray();

    public string? Notice => File.Exists(Status) ? File.ReadAllText(Status) : null;
    public bool IsStaged => Directory.Exists(Pending);

    public async Task DownloadAsync(string output, string password)
    {
        CheckPassword(password);
        await Task.Run(() => PortableTransfer.Export(dataDirectory, output, workspaceSettings, password));
    }

    public async Task StageAsync(Stream input, string password)
    {
        CheckPassword(password);
        await gate.WaitAsync();
        var upload = Path.Combine(dataDirectory, "traslado-" + Guid.NewGuid().ToString("N") + ".upload");
        try
        {
            if (IsStaged) throw new InvalidOperationException("Aplica o cancela primero la copia pendiente.");
            await using (var file = File.Create(upload)) await input.CopyToAsync(file);
            await Task.Run(() =>
            {
                PortableTransfer.Import(Pending, upload, password);
                try { DatabaseRestore.Inspect(Path.Combine(Pending, Database), Migrations); }
                catch { Directory.Delete(Pending, recursive: true); throw; }
            });
        }
        finally
        {
            File.Delete(upload);
            gate.Release();
        }
    }

    public async Task CancelAsync()
    {
        await gate.WaitAsync();
        try { if (IsStaged) Directory.Delete(Pending, recursive: true); }
        finally { gate.Release(); }
    }

    // Called under the process-wide database lock before starting the web server.
    public void Apply()
    {
        if (!IsStaged) return;
        var database = Path.Combine(dataDirectory, Database);
        var targetSettings = Path.Combine(dataDirectory, Settings);
        var previousSettings = File.Exists(targetSettings) ? File.ReadAllBytes(targetSettings) : null;
        var incoming = Path.Combine(Pending, Settings);
        var newSettings = targetSettings + ".transfer";
        try
        {
            if (File.Exists(incoming))
            {
                using var parsed = JsonDocument.Parse(File.ReadAllBytes(incoming));
                if (parsed.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Configuración inválida.");
                File.Copy(incoming, newSettings, overwrite: true);
            }
            var avatars = Path.Combine(Pending, "Avatares");
            if (Directory.Exists(avatars))
            {
                var destination = Directory.CreateDirectory(Path.Combine(dataDirectory, "Avatares"));
                foreach (var avatar in Directory.EnumerateFiles(avatars))
                {
                    var target = Path.Combine(destination.FullName, Path.GetFileName(avatar));
                    if (!File.Exists(target)) File.Copy(avatar, target);
                }
            }
            if (File.Exists(newSettings)) File.Move(newSettings, targetSettings, overwrite: true);
            string? backup;
            try { backup = DatabaseRestore.Restore(database, Path.Combine(Pending, Database), Migrations); }
            catch
            {
                if (previousSettings is not null) File.WriteAllBytes(targetSettings, previousSettings);
                else if (File.Exists(incoming)) File.Delete(targetSettings);
                throw;
            }
            var completed = Path.Combine(dataDirectory, "TrasladoAplicado-" + Guid.NewGuid().ToString("N"));
            Directory.Move(Pending, completed);
            File.WriteAllText(Status, backup is null
                ? "Copia principal restaurada."
                : $"Copia principal restaurada. Base anterior guardada en Backups/{Path.GetFileName(backup)}.");
            // The incoming database and configuration have already been installed.
            Directory.Delete(completed, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or JsonException or SqliteException or UnauthorizedAccessException or InvalidOperationException)
        {
            File.WriteAllText(Status, "No se pudo terminar el traslado. Revisa el espacio y los permisos y comprueba el estado de la copia pendiente.");
        }
        finally { File.Delete(newSettings); }
    }

    private static void CheckPassword(string password)
    {
        if (password.Length is < 12 or > 128) throw new ArgumentException("Usa una contraseña de entre 12 y 128 caracteres.");
    }
}
