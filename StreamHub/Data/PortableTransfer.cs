using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace StreamHub.Data;

internal static class PortableTransfer
{
    private static readonly byte[] Header = "STREAMHUB-TRANSFER-1"u8.ToArray();
    private const int Limit = 128 * 1024 * 1024;
    private const string Database = "streamhub-perfiles.db";
    private const string Settings = "Configuracion/streamhub.settings.json";

    internal static int Run(string[] args, string dataDirectory)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            var passwordFromStdin = args.Length > 2 && args[^1] == "--password-stdin";
            if (passwordFromStdin) args = args[..^1];
            if (args.Length < 2 || args.Length > (args[0] == "--export-transfer" ? 3 : 2))
                throw new ArgumentException("Indica un archivo de transferencia.");
            if (Console.IsInputRedirected != passwordFromStdin)
                throw new InvalidOperationException("Introduce la clave de forma interactiva o usa --password-stdin.");
            var password = passwordFromStdin ? Console.ReadLine() ?? "" : ReadPassword("Contraseña de transferencia: ");
            if (password.Length < 12) throw new ArgumentException("Usa una contraseña de al menos 12 caracteres.");
            if (args[0] == "--export-transfer")
            {
                if (!passwordFromStdin && password != ReadPassword("Repite la contraseña: "))
                    throw new ArgumentException("Las contraseñas no coinciden.");
                Export(dataDirectory, args[1], args.Length == 3 ? args[2] : null, password);
            }
            else if (args[0] == "--merge-transfer-history")
                Console.WriteLine($"Registros de historial añadidos: {MergeHistory(dataDirectory, args[1], password)}.");
            else Import(dataDirectory, args[1], password);
            Console.WriteLine("Transferencia completada.");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or JsonException or ArgumentException or InvalidOperationException
            or UnauthorizedAccessException or SqliteException or CryptographicException or InvalidDataException)
        {
            Console.Error.WriteLine(ex is CryptographicException ? "Contraseña incorrecta o archivo de transferencia dañado." : ex.Message);
            return 1;
        }
    }

    private static string ReadPassword(string prompt)
    {
        Console.Write(prompt);
        var input = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (input.Length > 0) input.Length--;
            }
            else if (!char.IsControl(key.KeyChar)) input.Append(key.KeyChar);
        }
        Console.WriteLine();
        return input.ToString();
    }

    private static int MergeHistory(string dataDirectory, string input, string password)
    {
        var database = Path.Combine(dataDirectory, Database);
        if (!File.Exists(database)) throw new FileNotFoundException("Falta la base de datos de destino.", database);
        var scratch = Directory.CreateTempSubdirectory("streamhub-history-");
        try
        {
            var source = Path.Combine(scratch.FullName, "copy");
            Import(source, input, password);
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = database, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
            connection.Open();
            using (var attach = connection.CreateCommand())
            {
                attach.CommandText = "ATTACH DATABASE $database AS incoming";
                attach.Parameters.AddWithValue("$database", Path.Combine(source, Database));
                attach.ExecuteNonQuery();
            }
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            const string MatchProfiles = """
                WITH destination AS (
                    SELECT Name, MIN(Id) AS Id FROM main.Profiles
                    GROUP BY Name COLLATE NOCASE HAVING COUNT(*) = 1
                ), origin AS (
                    SELECT Name, MIN(Id) AS Id FROM incoming.Profiles
                    GROUP BY Name COLLATE NOCASE HAVING COUNT(*) = 1
                )
                """;
            command.CommandText = MatchProfiles + "\n" + """
                INSERT INTO main.WatchProgress
                    (ProfileId, TmdbId, MediaType, SeasonNumber, EpisodeNumber, Watched, PositionPercent, UpdatedAt,
                     PositionSeconds, DurationSeconds, HiddenFromContinue)
                SELECT destination.Id, p.TmdbId, p.MediaType, p.SeasonNumber, p.EpisodeNumber, p.Watched, p.PositionPercent, p.UpdatedAt,
                       p.PositionSeconds, p.DurationSeconds, 1
                FROM incoming.WatchProgress AS p
                JOIN origin ON origin.Id = p.ProfileId
                JOIN destination ON destination.Name = origin.Name COLLATE NOCASE
                ON CONFLICT(ProfileId, TmdbId, MediaType, SeasonNumber, EpisodeNumber) DO NOTHING
                """;
            var added = command.ExecuteNonQuery();
            command.CommandText = MatchProfiles + "\n" + """
                INSERT INTO main.WatchlistItems (ProfileId, TmdbId, MediaType, AddedAt)
                SELECT destination.Id, item.TmdbId, item.MediaType, item.AddedAt
                FROM incoming.WatchlistItems AS item
                JOIN origin ON origin.Id = item.ProfileId
                JOIN destination ON destination.Name = origin.Name COLLATE NOCASE
                ON CONFLICT(ProfileId, TmdbId, MediaType) DO NOTHING
                """;
            command.ExecuteNonQuery();
            transaction.Commit();
            return added;
        }
        finally { scratch.Delete(recursive: true); }
    }

    internal static void Export(string dataDirectory, string output, string? workspaceSettings, string password)
    {
        var database = Path.Combine(dataDirectory, Database);
        if (!File.Exists(database)) throw new FileNotFoundException("No se encontró la base local de StreamHub.", database);
        var temp = Directory.CreateTempSubdirectory("streamhub-transfer-");
        try
        {
            var copy = DatabaseBackup.Create(database, temp.FullName);
            RemoveBrowserSessions(copy);
            using var payload = new MemoryStream();
            using (var zip = new ZipArchive(payload, ZipArchiveMode.Create, leaveOpen: true))
            {
                zip.CreateEntryFromFile(copy, Database);
                var settings = MergeSettings(workspaceSettings, Path.Combine(dataDirectory, Settings));
                using (var stream = zip.CreateEntry(Settings).Open()) JsonSerializer.Serialize(stream, settings);
                var avatars = Path.Combine(dataDirectory, "Avatares");
                if (Directory.Exists(avatars))
                    foreach (var avatar in Directory.EnumerateFiles(avatars))
                        zip.CreateEntryFromFile(avatar, "Avatares/" + Path.GetFileName(avatar));
            }
            if (payload.Length > Limit) throw new InvalidDataException("La transferencia supera el tamaño admitido.");

            var salt = RandomNumberGenerator.GetBytes(16);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var key = DeriveKey(password, salt);
            var bytes = payload.GetBuffer().AsSpan(0, (int)payload.Length);
            var ciphertext = new byte[bytes.Length];
            var tag = new byte[16];
            try
            {
                using var aes = new AesGcm(key, tag.Length);
                aes.Encrypt(nonce, bytes, ciphertext, tag, Header);
                using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                file.Write(Header);
                file.Write(salt);
                file.Write(nonce);
                file.Write(tag);
                file.Write(ciphertext);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        finally { temp.Delete(recursive: true); }
    }

    private static JsonObject MergeSettings(string? workspaceSettings, string settingsFile)
    {
        var result = new JsonObject();
        foreach (var source in new[] { workspaceSettings, settingsFile })
        {
            if (source is null || !File.Exists(source)) continue;
            if (JsonNode.Parse(File.ReadAllText(source), documentOptions: new JsonDocumentOptions
                { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) is not JsonObject incoming)
                continue;
            foreach (var (section, value) in incoming)
            {
                if (section is not ("Tmdb" or "HDFull" or "OpenSubtitles" or "SubDL" or "Casting" or
                    "ExperimentalSources" or "Cuevana")) continue;
                if (value is JsonObject entries && result[section] is JsonObject destination)
                {
                    foreach (var (name, item) in entries) destination[name] = item?.DeepClone();
                }
                else result[section] = value?.DeepClone();
            }
        }
        return result;
    }

    private static void RemoveBrowserSessions(string file)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = file, Pooling = false }.ToString());
        connection.Open();
        using var sql = connection.CreateCommand();
        sql.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'table' AND name = 'HDFullAccounts'";
        if (Convert.ToInt64(sql.ExecuteScalar()) == 0) return;
        sql.CommandText = "PRAGMA secure_delete = ON; UPDATE HDFullAccounts SET ProtectedCookies = NULL; VACUUM;";
        sql.ExecuteNonQuery();
    }

    internal static void Import(string dataDirectory, string input, string password)
    {
        var destination = Path.GetFullPath(dataDirectory);
        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
            throw new InvalidOperationException("La carpeta de datos de destino ya contiene datos. Consérvalos y usa una carpeta vacía para la transferencia.");
        var file = new FileInfo(input);
        if (file.Length > Limit + Header.Length + 44 || file.Length <= Header.Length + 44)
            throw new InvalidDataException("Tamaño de transferencia no válido.");
        var bytes = File.ReadAllBytes(input);
        var clear = new byte[bytes.Length - Header.Length - 44];
        if (!bytes.AsSpan(0, Header.Length).SequenceEqual(Header)) throw new InvalidDataException("Formato de transferencia no válido.");

        var salt = bytes.AsSpan(Header.Length, 16);
        var nonce = bytes.AsSpan(Header.Length + 16, 12);
        var tag = bytes.AsSpan(Header.Length + 28, 16);
        var key = DeriveKey(password, salt);
        var temporary = destination + ".import-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var aes = new AesGcm(key, tag.Length))
                aes.Decrypt(nonce, bytes.AsSpan(Header.Length + 44), tag, clear, Header);

            using var zip = new ZipArchive(new MemoryStream(clear), ZipArchiveMode.Read);
            var expanded = 0L;
            Directory.CreateDirectory(temporary);
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName;
                if (name is not (Database or Settings) &&
                    !(name.StartsWith("Avatares/", StringComparison.Ordinal) &&
                      name.Length > 9 && Path.GetFileName(name) == name[9..] &&
                      name.IndexOfAny(['\\', ':']) < 0 && !name.EndsWith("/.") && !name.EndsWith("/..")))
                    throw new InvalidDataException("La transferencia incluye un archivo no admitido.");
                if ((expanded += entry.Length) > Limit) throw new InvalidDataException("La transferencia extraída supera el tamaño admitido.");
                var output = Path.Combine(temporary, name);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                entry.ExtractToFile(output);
            }
            if (!File.Exists(Path.Combine(temporary, Database)))
                throw new InvalidDataException("La transferencia no contiene la base de StreamHub.");
            if (Directory.Exists(destination)) Directory.Delete(destination, recursive: false);
            Directory.Move(temporary, destination);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(clear);
            if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true);
        }
    }

    private static byte[] DeriveKey(string password, ReadOnlySpan<byte> salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, 600_000, HashAlgorithmName.SHA256, 32);
}
