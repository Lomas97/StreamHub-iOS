using Microsoft.Data.Sqlite;

namespace StreamHub.Data;

public static class DatabaseRestore
{
    public static FileStream Lock(string databasePath) =>
        new(databasePath + ".streamhub-lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    public static int Guide(string databasePath, string backupPath, IReadOnlyList<string> migrations)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var plan = Inspect(backupPath, migrations);
        Console.WriteLine($"Copia v\u00e1lida. Perfiles: {plan.Profiles}. Migraciones: {plan.MigrationCount}.");
        Console.WriteLine($"Base de destino: {databasePath}");
        Console.WriteLine("Para sustituir esta base, escribe RESTAURAR. Cualquier otra respuesta cancela.");
        if (Console.ReadLine() != "RESTAURAR") return 0;
        var saved = Restore(databasePath, backupPath, migrations);
        Console.WriteLine(saved is null ? "Restauraci\u00f3n completada." : $"Restauraci\u00f3n completada. Copia anterior: {saved}");
        return 0;
    }

    public static (long Profiles, int MigrationCount) Inspect(string source, IReadOnlyList<string> migrations)
    {
        using var connection = Open(source, SqliteOpenMode.ReadOnly);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        if (!Equals(command.ExecuteScalar(), "ok")) throw new InvalidDataException("La copia de SQLite est\u00e1 da\u00f1ada.");
        command.CommandText = "PRAGMA foreign_key_check";
        using (var check = command.ExecuteReader())
            if (check.Read()) throw new InvalidDataException("La copia contiene relaciones inv\u00e1lidas.");
        command.CommandText = """SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" """;
        var applied = new List<string>();
        using (var rows = command.ExecuteReader())
            while (rows.Read()) applied.Add(rows.GetString(0));
        if (applied.Count == 0 || !applied.SequenceEqual(migrations.Take(applied.Count)))
            throw new InvalidDataException("El esquema de la copia no es compatible con esta versi\u00f3n de StreamHub.");
        command.CommandText = """SELECT COUNT(*) FROM "Profiles" """;
        return ((long)command.ExecuteScalar()!, applied.Count);
    }

    // The caller holds the application data-directory lock during inspection and replacement.
    public static string? Restore(string databasePath, string sourcePath, IReadOnlyList<string> migrations)
    {
        if (string.Equals(Path.GetFullPath(databasePath), Path.GetFullPath(sourcePath),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("Selecciona una copia distinta de la base activa.");
        var staging = Path.Combine(Path.GetDirectoryName(databasePath)!, "Backups");
        var candidate = DatabaseBackup.Create(sourcePath, staging);
        try
        {
            Inspect(candidate, migrations);
            if (!File.Exists(databasePath))
            {
                File.Move(candidate, databasePath);
                return null;
            }

            var previous = DatabaseBackup.Create(databasePath, staging);
            using var destination = Open(databasePath, SqliteOpenMode.ReadWrite);
            using (var command = destination.CreateCommand())
            {
                command.CommandText = "PRAGMA journal_mode=DELETE";
                if (!string.Equals(command.ExecuteScalar() as string, "delete", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("No se pudo cerrar el diario de SQLite. Cierra StreamHub y cualquier editor de bases de datos.");
            }
            if (File.Exists(databasePath + "-wal") || File.Exists(databasePath + "-journal"))
                throw new IOException("La base de datos sigue abierta o necesita recuperar su diario.");
            using var validated = Open(candidate, SqliteOpenMode.ReadOnly);
            validated.BackupDatabase(destination);
            return previous;
        }
        finally
        {
            if (File.Exists(candidate)) File.Delete(candidate);
        }
    }

    private static SqliteConnection Open(string filename, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = filename,
            Mode = mode,
            Pooling = false,
            DefaultTimeout = 3
        }.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }
}
