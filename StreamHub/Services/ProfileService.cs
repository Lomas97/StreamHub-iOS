using Microsoft.EntityFrameworkCore;
using StreamHub.Data;

namespace StreamHub.Services;

public interface IProfileService
{
    const int MaxProfiles = 5;

    Task<List<Profile>> GetProfilesAsync(CancellationToken ct = default);
    Task<Profile?> GetAsync(int id, CancellationToken ct = default);
    Task<Profile> SaveAsync(Profile profile, CancellationToken ct = default);
    Task DeleteAsync(int id, CancellationToken ct = default);
    Task SetProvidersAsync(int profileId, IEnumerable<(int Id, string Name)> providers, CancellationToken ct = default);
}

public class ProfileService(IDbContextFactory<ApplicationDbContext> factory) : IProfileService
{
    public async Task<List<Profile>> GetProfilesAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Profiles.Include(p => p.Providers).AsNoTracking()
            .OrderBy(p => p.Id).ToListAsync(ct);
    }

    public async Task<Profile?> GetAsync(int id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Profiles.Include(p => p.Providers).AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id, ct);
    }

    public async Task<Profile> SaveAsync(Profile profile, CancellationToken ct = default)
    {
        var name = profile.Name.Trim();
        if (name.Length == 0) throw new InvalidOperationException("El nombre del perfil es obligatorio.");

        await using var db = await factory.CreateDbContextAsync(ct);

        if (await db.Profiles.AnyAsync(p => p.Name == name && p.Id != profile.Id, ct))
            throw new InvalidOperationException("Ya existe un perfil con ese nombre.");

        Profile entity;
        if (profile.Id == 0)
        {
            if (await db.Profiles.CountAsync(ct) >= IProfileService.MaxProfiles)
                throw new InvalidOperationException($"Máximo {IProfileService.MaxProfiles} perfiles en total.");
            entity = new Profile();
            db.Profiles.Add(entity);
        }
        else
        {
            entity = await db.Profiles.FirstOrDefaultAsync(p => p.Id == profile.Id, ct)
                ?? throw new InvalidOperationException("Perfil no encontrado.");
        }

        entity.Name = name;
        entity.AvatarKey = profile.AvatarKey;
        entity.AvatarImage = profile.AvatarImage;
        entity.Language = profile.Language;
        entity.Region = profile.Region;
        if (PlaybackLanguage.IsPreference(profile.PreferredPlaybackLanguage))
            entity.PreferredPlaybackLanguage = profile.PreferredPlaybackLanguage;
        await db.SaveChangesAsync(ct);
        return entity;
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var entity = await db.Profiles.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (entity is null) return;
        db.Profiles.Remove(entity);
        await db.SaveChangesAsync(ct);
    }

    public async Task SetProvidersAsync(int profileId, IEnumerable<(int Id, string Name)> providers, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var existing = await db.UserProviders.Where(p => p.ProfileId == profileId).ToListAsync(ct);
        db.UserProviders.RemoveRange(existing);
        foreach (var (pid, pname) in providers.DistinctBy(p => p.Id))
            db.UserProviders.Add(new UserProvider { ProfileId = profileId, ProviderId = pid, ProviderName = pname });
        await db.SaveChangesAsync(ct);
    }
}
