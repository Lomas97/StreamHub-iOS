using System.Text.Json;

namespace StreamHub.Services;

/// <summary>
/// Salud de cada servidor en este equipo: cuándo reprodujo y cuándo falló por última vez. Ordena el selector
/// (los que han fallado hace poco, al final) y decide el siguiente servidor en el cambio automático.
/// Solo guarda proveedor y host, nunca direcciones completas ni títulos.
/// </summary>
public sealed class ServerHealth
{
    public sealed record Entry(int Successes, int Failures, DateTimeOffset? LastSuccess, DateTimeOffset? LastFailure);

    private static readonly TimeSpan Recent = TimeSpan.FromHours(12);
    private static readonly TimeSpan Memory = TimeSpan.FromDays(14);
    private readonly Lock gate = new();
    private readonly string? path;
    private readonly TimeProvider clock;
    private Dictionary<string, Entry> entries;

    public ServerHealth(string? path, TimeProvider? clock = null)
    {
        this.path = path;
        this.clock = clock ?? TimeProvider.System;
        entries = Load(path);
    }

    /// <summary>Clave estable del servidor: proveedor y host (HDFull TV · powvideo.org, Cuevana · vidlink.pro…).</summary>
    public static string? Key(PlaybackSource source) =>
        source.Url is { IsAbsoluteUri: true } url
            ? $"{source.SourceId ?? source.Provider ?? "fuente"}|{url.IdnHost}".ToLowerInvariant()
            : null;

    public void Success(PlaybackSource source) => Update(source, success: true);
    public void Failure(PlaybackSource source) => Update(source, success: false);

    public Entry? Get(PlaybackSource source)
    {
        if (Key(source) is not { } key) return null;
        lock (gate) return entries.GetValueOrDefault(key);
    }

    /// <summary>
    /// Menor es mejor. 0 = funcionó y no ha fallado después; 1 = sin datos; 2 = falló hace tiempo;
    /// 3 = falló en las últimas horas y no ha vuelto a funcionar.
    /// </summary>
    public int Rank(PlaybackSource source)
    {
        if (Get(source) is not { } entry) return 1;
        var now = clock.GetUtcNow();
        var failedAfterSuccess = entry.LastFailure is { } failed && (entry.LastSuccess is not { } ok || failed > ok);
        if (!failedAfterSuccess) return entry.LastSuccess is not null ? 0 : 1;
        return now - entry.LastFailure < Recent ? 3 : 2;
    }

    /// <summary>Si falló hace poco, texto corto para el selector («falló hace 2 h»).</summary>
    public string? Note(PlaybackSource source)
    {
        if (Rank(source) != 3 || Get(source)?.LastFailure is not { } failed) return null;
        var minutes = (int)Math.Max(1, (clock.GetUtcNow() - failed).TotalMinutes);
        return minutes < 60 ? $"falló hace {minutes} min" : $"falló hace {minutes / 60} h";
    }

    /// <summary>Ordena de forma estable: dentro del orden que ya trae cada lista, los que fallan van al final.</summary>
    public IEnumerable<PlaybackSource> Order(IEnumerable<PlaybackSource> sources) =>
        sources.Select((source, index) => (source, index))
            .OrderBy(item => Rank(item.source) == 3)
            .ThenBy(item => item.index)
            .Select(item => item.source);

    private void Update(PlaybackSource source, bool success)
    {
        if (Key(source) is not { } key) return;
        var now = clock.GetUtcNow();
        Dictionary<string, Entry> snapshot;
        lock (gate)
        {
            var old = entries.GetValueOrDefault(key) ?? new Entry(0, 0, null, null);
            // Un éxito por sesión basta; no se reescribe el archivo en cada muestra de progreso.
            if (success && old.LastSuccess is { } last && now - last < TimeSpan.FromMinutes(10) &&
                (old.LastFailure is null || old.LastFailure < last)) return;
            entries[key] = success
                ? old with { Successes = Math.Min(old.Successes + 1, 10_000), LastSuccess = now }
                : old with { Failures = Math.Min(old.Failures + 1, 10_000), LastFailure = now };
            foreach (var stale in entries.Where(item => now - Latest(item.Value) > Memory).Select(item => item.Key).ToArray())
                entries.Remove(stale);
            snapshot = new(entries);
        }
        Save(snapshot);
    }

    private static DateTimeOffset Latest(Entry entry) =>
        new[] { entry.LastSuccess, entry.LastFailure }.Max() ?? DateTimeOffset.MinValue;

    private static Dictionary<string, Entry> Load(string? path)
    {
        try
        {
            if (path is null || !File.Exists(path) || new FileInfo(path).Length > 512 * 1024) return [];
            return JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private void Save(Dictionary<string, Entry> snapshot)
    {
        if (path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(snapshot));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
