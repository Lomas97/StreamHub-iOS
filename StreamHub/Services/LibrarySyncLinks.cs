using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using StreamHub.Data;

namespace StreamHub.Services;

internal sealed class LibrarySyncLinks(IDbContextFactory<ApplicationDbContext> factory,
    IDataProtectionProvider protection, IConfiguration configuration)
{
    internal record Link(int Profile, LanPairingCode Pairing, string? Stamp);
    internal record Status(bool Succeeded, DateTimeOffset CheckedAt);
    private readonly ConcurrentDictionary<int, (string? Stamp, Status Status)> statuses = new();
    internal event Action<int>? Changed;
    private int Port => configuration.GetValue("Features:PersonalShortcuts", true)
        ? LanPairingCode.PersonalPort : LanPairingCode.FriendsPort;

    private IDataProtector Protector(int profile) => protection.CreateProtector("StreamHub.LibrarySync.Client.v1", profile.ToString(System.Globalization.CultureInfo.InvariantCulture));

    internal async Task<bool> SetAsync(int id, string? input, CancellationToken ct)
    {
        if (input is not null && Parse(input) is null) return false;
        await using var db = await factory.CreateDbContextAsync(ct);
        var profile = await db.Profiles.FindAsync([id], ct);
        if (profile is null) return false;
        profile.SyncClientLink = input is null ? null : Protector(id).Protect(input.Trim());
        profile.SyncBaselineJson = null;
        await db.SaveChangesAsync(ct);
        statuses.TryRemove(id, out _);
        Changed?.Invoke(id);
        return true;
    }

    internal async Task<Link[]> ReadAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var stored = await db.Profiles.AsNoTracking().Where(p => p.SyncClientLink != null)
            .Select(p => new { p.Id, p.SyncClientLink }).ToListAsync(ct);
        var result = new List<Link>();
        foreach (var item in stored)
        {
            try
            {
                if (Parse(Protector(item.Id).Unprotect(item.SyncClientLink!)) is { } pairing)
                    result.Add(new(item.Id, pairing, item.SyncClientLink));
            }
            catch (CryptographicException) { }
        }
        var claimed = stored.Select(item => item.Id).ToHashSet();
        foreach (var item in configuration.GetSection("SyncClient:Links").GetChildren())
            if (int.TryParse(item.Key, out var id) && id > 0 && !claimed.Contains(id) && Parse(item.Value) is { } pairing)
                result.Add(new(id, pairing, null));
        return [.. result];
    }

    internal void Record(Link link, bool success)
    {
        var previous = GetStatus(link.Profile, link.Stamp);
        statuses[link.Profile] = (link.Stamp, new(success, DateTimeOffset.UtcNow));
        if (previous?.Succeeded != success) Changed?.Invoke(link.Profile);
    }

    internal Status? GetStatus(int profile, string? stamp) =>
        statuses.TryGetValue(profile, out var status) && status.Stamp == stamp ? status.Status : null;

    private LanPairingCode? Parse(string? input) => LanPairingCode.TryParse(input, out var code) &&
        code!.Address.Port == Port && code.Credential.Contains('.') ? code : null;
}
