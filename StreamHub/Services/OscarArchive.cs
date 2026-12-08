using System.Net;
using System.Net.Http.Headers;
using Microsoft.Data.Sqlite;

namespace StreamHub.Services;

public sealed record OscarArchiveFilm(int Id, string Title, string? OriginalTitle, int? Year, string? Imdb,
    IReadOnlyList<OscarArchiveNomination> Candidatures)
{
    public int LastCeremony => Candidatures.Max(nomination => nomination.Ceremony);
    public int Nominations => Candidatures.Count;
    public int Wins => Candidatures.Count(nomination => nomination.Winner);
}

public sealed record OscarArchiveNomination(string Category, string? Nominee, bool Winner, int Ceremony)
{
    public string Label => Category.Trim().ToUpperInvariant() switch
    {
        "BEST PICTURE" or "OUTSTANDING PICTURE" or "OUTSTANDING PRODUCTION" or "OUTSTANDING MOTION PICTURE" => "Mejor película",
        "ACTOR" or "ACTOR IN A LEADING ROLE" => "Mejor actor",
        "ACTRESS" or "ACTRESS IN A LEADING ROLE" => "Mejor actriz",
        "ACTOR IN A SUPPORTING ROLE" => "Mejor actor de reparto",
        "ACTRESS IN A SUPPORTING ROLE" => "Mejor actriz de reparto",
        "DIRECTING" => "Mejor dirección",
        "WRITING (ORIGINAL SCREENPLAY)" => "Mejor guion original",
        "WRITING (ADAPTED SCREENPLAY)" => "Mejor guion adaptado",
        "ANIMATED FEATURE FILM" => "Mejor película de animación",
        "INTERNATIONAL FEATURE FILM" or "FOREIGN LANGUAGE FILM" => "Mejor película internacional",
        "DOCUMENTARY FEATURE FILM" or "DOCUMENTARY (FEATURE)" => "Mejor documental",
        "CINEMATOGRAPHY" => "Mejor fotografía",
        "FILM EDITING" => "Mejor montaje",
        "COSTUME DESIGN" => "Mejor vestuario",
        "MUSIC (ORIGINAL SCORE)" => "Mejor banda sonora original",
        "MUSIC (ORIGINAL SONG)" => "Mejor canción original",
        "VISUAL EFFECTS" or "SPECIAL EFFECTS" => "Mejores efectos visuales",
        "SOUND" or "SOUND RECORDING" => "Mejor sonido",
        "SOUND EDITING" => "Mejor edición de sonido",
        "SOUND MIXING" => "Mejor mezcla de sonido",
        "PRODUCTION DESIGN" or "ART DIRECTION" => "Mejor diseño de producción",
        "MAKEUP AND HAIRSTYLING" => "Mejor maquillaje y peluquería",
        "CASTING" => "Mejor casting",
        _ => Category
    };

    internal int Priority => Label switch
    {
        "Mejor película" => 0,
        "Mejor actor" or "Mejor actriz" => 1,
        "Mejor actor de reparto" or "Mejor actriz de reparto" => 2,
        _ => 3
    };
}
public sealed record OscarArchiveSnapshot(OscarArchiveFilm[] Films, int Ceremony);

internal sealed class OscarArchive(HttpClient http, string dataDirectory, ILogger<OscarArchive> logger)
{
    private const string SourceUrl = "https://raw.githubusercontent.com/whorwhey/oscar-db/main/oscars.db";
    private const int MaxBytes = 20 * 1024 * 1024;
    private readonly SemaphoreSlim gate = new(1);
    private readonly string path = Path.Combine(dataDirectory, "OscarArchive", "oscars.db");
    private OscarArchiveSnapshot? snapshot;
    private DateTimeOffset nextCheck;

    public async Task<OscarArchiveSnapshot?> GetAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (DateTimeOffset.UtcNow < nextCheck) return snapshot;
            if (snapshot is null && File.Exists(path))
            {
                try { snapshot = await ReadAsync(path, ct); }
                catch (Exception ex) when (ex is SqliteException or IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    logger.LogWarning(ex, "No se pudo leer la copia local del hist\u00f3rico de los Oscar.");
                }
            }
            if (snapshot is not null && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromDays(1))
            {
                nextCheck = File.GetLastWriteTimeUtc(path).AddDays(1);
                return snapshot;
            }

            try
            {
                await RefreshAsync(ct);
                nextCheck = DateTimeOffset.UtcNow.AddDays(1);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or SqliteException or UnauthorizedAccessException ||
                ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "No se pudo actualizar el hist\u00f3rico de los Oscar.");
                nextCheck = DateTimeOffset.UtcNow.AddMinutes(15);
            }
            return snapshot;
        }
        finally { gate.Release(); }
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var etagPath = path + ".etag";
        using var request = new HttpRequestMessage(HttpMethod.Get, SourceUrl);
        if (snapshot is not null && File.Exists(etagPath) &&
            EntityTagHeaderValue.TryParse(await File.ReadAllTextAsync(etagPath, ct), out var tag))
            request.Headers.IfNoneMatch.Add(tag);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode == HttpStatusCode.NotModified && snapshot is not null)
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            return;
        }
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxBytes) throw new InvalidDataException("Oscar archive is too large.");

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[64 * 1024];
                int size;
                while ((size = await input.ReadAsync(buffer.AsMemory(), token)) > 0)
                {
                    if (output.Length + size > MaxBytes) throw new InvalidDataException("Oscar archive is too large.");
                    await output.WriteAsync(buffer.AsMemory(0, size), token);
                }
            }

            var updated = await ReadAsync(temporary, token);
            if (updated.Films.Length < 1000 || updated.Ceremony < (snapshot?.Ceremony ?? 98))
                throw new InvalidDataException("Oscar archive is incomplete.");
            if (File.Exists(etagPath)) File.Delete(etagPath);
            File.Move(temporary, path, overwrite: true);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            snapshot = updated;
            if (response.Headers.ETag is { } etag)
                await File.WriteAllTextAsync(etagPath, etag.ToString(), token);
        }
        finally { File.Delete(temporary); }
    }

    internal static async Task<OscarArchiveSnapshot> ReadAsync(string file, CancellationToken ct)
    {
        await using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        await db.OpenAsync(ct);
        await using var command = db.CreateCommand();
        command.CommandText = """
            SELECT f.film_id, f.title, f.original_title, f.release_year, f.imdb_id,
                   n.raw_category, n.official_name, n.is_winner, n.ceremony
            FROM films f
            JOIN nomination_films nf ON nf.film_id = f.film_id
            JOIN nominations n ON n.nomination_id = nf.nomination_id
            ORDER BY f.title COLLATE NOCASE, f.film_id, n.ceremony, n.nomination_id
            """;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<OscarArchiveFilm>();
        List<OscarArchiveNomination> nominations = [];
        while (await reader.ReadAsync(ct))
        {
            var filmId = reader.GetInt32(0);
            if (rows.Count == 0 || rows[^1].Id != filmId)
            {
                nominations = [];
                rows.Add(new(filmId, reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                    nominations));
            }

            nominations.Add(new(reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.GetBoolean(7), reader.GetInt32(8)));
        }
        return new(rows.ToArray(), rows.Count == 0 ? 0 : rows.Max(film => film.LastCeremony));
    }
}
