using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using Microsoft.JSInterop;
using Microsoft.EntityFrameworkCore;
using StreamHub.Data;

namespace StreamHub.Services;

public sealed record HomeSection(string Id, string Label, bool Visible = true);
public sealed record ProfileExperience(string? Audio = null, string? Subtitles = null, bool Television = false,
    HomeSection[]? Sections = null, bool SkipSegments = true, int? AutoNextSeconds = null);

public sealed class ProfileExperienceStore(ProtectedLocalStorage storage, IDbContextFactory<ApplicationDbContext> factory)
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    public static IReadOnlyList<HomeSection> DefaultSections { get; } = Array.AsReadOnly(new[]
    {
        new HomeSection("continue", "Continuar viendo"), new HomeSection("week", "Recomendaciones de la semana"),
        new HomeSection("personal", "Para ti"), new HomeSection("watchlist", "Mi lista"),
        new HomeSection("newmovies", "Novedades de películas"), new HomeSection("newtv", "Novedades de series"),
        new HomeSection("top", "Top 10 semanal"),
        new HomeSection("oscar-latest", "Nominadas al Óscar · Última edición"),
        new HomeSection("oscar-history", "Nominadas al Óscar · Selección histórica"), new HomeSection("genres", "Géneros")
    });

    private static string Key(int profileId) => $"streamhub.experience.{profileId}";

    public async Task<ProfileExperience> GetAsync(int profileId)
    {
        if (profileId <= 0) return new();
        var browser = await GetBrowserAsync(profileId);
        await using var db = await factory.CreateDbContextAsync();
        var profile = db.Profiles.Where(item => item.Id == profileId);
        var stored = await profile.Select(item => item.ExperienceJson).SingleOrDefaultAsync();
        if (stored is null && browser is not null)
        {
            var legacy = Encode(browser);
            var imported = await profile.Where(item => item.ExperienceJson == null)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.ExperienceJson, legacy));
            stored = imported == 1 ? legacy : await profile.Select(item => item.ExperienceJson).SingleOrDefaultAsync();
        }
        var persistent = stored is null ? browser ?? new() : Decode(stored);
        if (persistent.AutoNextSeconds is null && await ReadLegacyAutoNextAsync(profileId) is { } delay)
        {
            var imported = persistent with { AutoNextSeconds = delay };
            var json = Encode(imported);
            var updated = await profile.Where(item => item.ExperienceJson == stored)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.ExperienceJson, json));
            if (updated != 0) persistent = imported;
            else if (await profile.Select(item => item.ExperienceJson).SingleOrDefaultAsync() is { } latest)
                persistent = Decode(latest);
        }
        return persistent with { Television = browser?.Television ?? false };
    }

    public async ValueTask SaveAsync(int profileId, ProfileExperience value)
    {
        if (profileId <= 0) return;
        var json = Encode(value);
        await using var db = await factory.CreateDbContextAsync();
        var updated = await db.Profiles.Where(item => item.Id == profileId)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.ExperienceJson, json));
        if (updated != 0) await storage.SetAsync(Key(profileId), value);
    }

    internal static string Encode(ProfileExperience value) =>
        JsonSerializer.Serialize(value with { Television = false }, Json);

    internal static ProfileExperience Decode(string raw) =>
        JsonSerializer.Deserialize<ProfileExperience>(raw, Json) ?? new();

    internal static SyncExperience? ReadForSync(string? raw)
    {
        if (raw is null) return null;
        var stored = Decode(raw);
        var experience = new SyncExperience(
            PlaybackLanguage.IsPreference(stored.Audio) ? stored.Audio : null,
            stored.Subtitles is "off" or "es" or "en" or "fr" or "pt" ? stored.Subtitles : null,
            stored.SkipSegments, [.. (stored.Sections ?? [])
                .Where(section => section is not null)
                .DistinctBy(section => section.Id).Select(section => new SyncHomeSection(section.Id, section.Visible))],
            SyncExperience.ValidAutoNext(stored.AutoNextSeconds) ? stored.AutoNextSeconds : null);
        return experience.Valid ? experience : null;
    }

    internal static string EncodeForSync(SyncExperience experience) =>
        Encode(new(experience.Audio, experience.Subtitles, Sections: [.. experience.Sections
            .Select(section => new HomeSection(section.Id, section.Id, section.Visible))], SkipSegments: experience.SkipSegments,
            AutoNextSeconds: experience.AutoNextSeconds));

    private async Task<int?> ReadLegacyAutoNextAsync(int profileId)
    {
        try
        {
            var stored = await storage.GetAsync<int>($"streamhub.auto-next.{profileId}");
            return stored.Success && SyncExperience.ValidAutoNext(stored.Value) ? stored.Value : null;
        }
        catch (Exception ex) when (ex is JSException or CryptographicException or JsonException or InvalidOperationException)
        { return null; }
    }

    private async Task<ProfileExperience?> GetBrowserAsync(int profileId)
    {
        try { return (await storage.GetAsync<ProfileExperience>(Key(profileId))).Value; }
        catch (Exception ex) when (ex is JSException or CryptographicException or JsonException or InvalidOperationException)
        { return null; }
    }

    public static HomeSection[] Sections(ProfileExperience value)
    {
        var known = DefaultSections.ToDictionary(item => item.Id);
        return (value.Sections ?? []).Where(item => known.ContainsKey(item.Id))
            .Select(item => known[item.Id] with { Visible = item.Visible })
            .Concat(DefaultSections).DistinctBy(item => item.Id).ToArray();
    }
}
