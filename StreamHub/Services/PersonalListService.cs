using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StreamHub.Data;

namespace StreamHub.Services;

public sealed record PersonalListItem(int TmdbId, string MediaType, DateTime AddedAt);
public sealed record PersonalListView(int Id, string Name, string Description, IReadOnlyList<PersonalListItem> Items)
{
    internal string? StoredItems { get; init; }
}
public sealed record PersonalListExport(string Name, string Description, PersonalListItem[] Items);

internal sealed class StalePersonalListException()
    : InvalidOperationException("La lista cambió o fue eliminada. Vuelve a abrirla para continuar.");

public sealed class PersonalListService(IDbContextFactory<ApplicationDbContext> factory)
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public async Task<List<PersonalListView>> GetAsync(int profileId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.PersonalLists.AsNoTracking().Where(row => row.ProfileId == profileId)
            .OrderBy(row => row.Name).ToListAsync(ct);
        return rows.Select(row => new PersonalListView(row.Id, row.Name, row.Description, Read(row)) { StoredItems = row.ItemsJson }).ToList();
    }

    public async Task SaveAsync(int profileId, int? listId, string name, string? description,
        IReadOnlyList<PersonalListItem>? items, CancellationToken ct, PersonalListView? expected = null)
    {
        name = name.Trim();
        description = description?.Trim() ?? "";
        if (name.Length is 0 or > 60 || description.Length > 500)
            throw new InvalidOperationException("Usa un nombre de hasta 60 caracteres y una descripción de hasta 500.");
        var content = items is null ? null : Encode(items);
        await using var db = await factory.CreateDbContextAsync(ct);
        var nameInUse = await db.PersonalLists.AnyAsync(row => row.ProfileId == profileId && row.Name == name &&
            (!listId.HasValue || row.Id != listId.Value), ct);
        if (nameInUse) throw new InvalidOperationException("Ya tienes una lista con ese nombre.");
        if (listId is { } id)
        {
            var query = db.PersonalLists.Where(row => row.Id == id && row.ProfileId == profileId);
            query = MatchSnapshot(query, expected);
            var changed = content is null ? await query.ExecuteUpdateAsync(set => set
                .SetProperty(row => row.Name, name).SetProperty(row => row.Description, description), ct)
                : await query.ExecuteUpdateAsync(set => set.SetProperty(row => row.Name, name)
                    .SetProperty(row => row.Description, description).SetProperty(row => row.ItemsJson, content), ct);
            if (changed == 0 && expected is not null) throw new StalePersonalListException();
            if (changed == 0) throw new InvalidOperationException("La lista no está disponible.");
        }
        else
        {
            db.PersonalLists.Add(new PersonalList { ProfileId = profileId, Name = name, Description = description,
                ItemsJson = content ?? "[]" });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteExtendedErrorCode: 2067 })
            { throw new InvalidOperationException("Ya tienes una lista con ese nombre.", ex); }
        }
    }

    public async Task AddAsync(int profileId, int listId, int tmdbId, string mediaType, CancellationToken ct)
    {
        if (tmdbId <= 0 || mediaType is not ("movie" or "tv")) return;
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.PersonalLists.Where(row => row.Id == listId && row.ProfileId == profileId);
        var item = new PersonalListItem(tmdbId, mediaType, DateTime.UtcNow);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var row = await query.AsNoTracking().SingleOrDefaultAsync(ct) ??
                throw new InvalidOperationException("La lista no está disponible.");
            var items = Read(row);
            if (items.Any(value => value.TmdbId == tmdbId && value.MediaType == mediaType)) return;
            var updated = Encode([.. items, item]);
            if (await query.Where(value => value.ItemsJson == row.ItemsJson)
                .ExecuteUpdateAsync(set => set.SetProperty(value => value.ItemsJson, updated), ct) != 0) return;
        }
        throw new InvalidOperationException("La lista cambió. Vuelve a intentarlo.");
    }

    public async Task DeleteAsync(int profileId, int id, CancellationToken ct, PersonalListView? expected = null)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.PersonalLists.Where(row => row.ProfileId == profileId && row.Id == id);
        var deleted = await MatchSnapshot(query, expected).ExecuteDeleteAsync(ct);
        if (deleted == 0 && expected is not null) throw new StalePersonalListException();
    }

    private static IQueryable<PersonalList> MatchSnapshot(IQueryable<PersonalList> query, PersonalListView? expected) =>
        expected is null ? query : query.Where(row => row.Id == expected.Id && row.Name == expected.Name &&
            row.Description == expected.Description && row.ItemsJson == expected.StoredItems);

    public static string Export(PersonalListView list) =>
        JsonSerializer.Serialize(new PersonalListExport(list.Name, list.Description, [.. list.Items]),
            new JsonSerializerOptions(Json) { WriteIndented = true });

    public Task ImportAsync(int profileId, string text, CancellationToken ct)
    {
        if (text.Length > 120_000) throw new InvalidOperationException("El archivo supera el tamaño permitido.");
        var parsed = JsonSerializer.Deserialize<PersonalListExport>(text, Json) ??
            throw new InvalidOperationException("El archivo debe contener una lista.");
        return SaveAsync(profileId, null, parsed.Name ?? "", parsed.Description, parsed.Items ?? [], ct);
    }

    private static PersonalListItem[] Read(PersonalList row) => JsonSerializer.Deserialize<PersonalListItem[]>(row.ItemsJson, Json) ?? [];

    private static string Encode(IReadOnlyList<PersonalListItem> items)
    {
        if (items.Count > 300 || items.Any(item => item is null || item.TmdbId <= 0 || item.MediaType is not ("movie" or "tv")))
            throw new InvalidOperationException("La lista admite hasta 300 películas o series válidas.");
        return JsonSerializer.Serialize(items.DistinctBy(item => (item.TmdbId, item.MediaType)), Json);
    }
}
