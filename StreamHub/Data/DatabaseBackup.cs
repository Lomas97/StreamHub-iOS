using Microsoft.Data.Sqlite;

namespace StreamHub.Data;

public static class DatabaseBackup
{
    public static string Create(string sourcePath, string folder)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, $"streamhub-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db");
        var sourceSettings = new SqliteConnectionStringBuilder { DataSource = sourcePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        var targetSettings = new SqliteConnectionStringBuilder { DataSource = target, Pooling = false };
        try
        {
            using var source = new SqliteConnection(sourceSettings.ToString());
            using var destination = new SqliteConnection(targetSettings.ToString());
            source.Open();
            destination.Open();
            source.BackupDatabase(destination);
            using var command = destination.CreateCommand();
            command.CommandText = "PRAGMA quick_check";
            if (!string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.Ordinal))
                throw new InvalidDataException("La copia de seguridad de StreamHub no superó la comprobación de SQLite.");
            return target;
        }
        catch
        {
            if (File.Exists(target)) File.Delete(target);
            throw;
        }
    }
}
