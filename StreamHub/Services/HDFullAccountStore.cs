using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using StreamHub.Data;

namespace StreamHub.Services;

public sealed class HDFullAccountStore(IDbContextFactory<ApplicationDbContext> factory, IDataProtectionProvider protection)
{
    public async Task<HDFullAccount?> ReadAsync(int id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.HDFullAccounts.AsNoTracking().SingleOrDefaultAsync(account => account.ProfileId == id, ct);
    }

    public async Task LinkAsync(int id, string username, Uri origin, CookieContainer cookies, CancellationToken ct)
    {
        var secret = Protect(id, origin, cookies);
        await using var db = await factory.CreateDbContextAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "HDFullAccounts" ("ProfileId", "Username", "Origin", "ProtectedCookies", "LinkId")
            VALUES ({id}, {username}, {origin.AbsoluteUri}, {secret}, {Guid.NewGuid()})
            ON CONFLICT ("ProfileId") DO UPDATE SET "Username" = excluded."Username", "Origin" = excluded."Origin",
                "ProtectedCookies" = excluded."ProtectedCookies", "LinkId" = excluded."LinkId"
            """, ct);
    }

    public async Task UpdateCookiesAsync(HDFullAccount account, Uri origin, CookieContainer? cookies, CancellationToken ct)
    {
        var secret = cookies is null ? null : Protect(account.ProfileId, origin, cookies);
        await using var db = await factory.CreateDbContextAsync(ct);
        await db.HDFullAccounts.Where(row => row.ProfileId == account.ProfileId && row.LinkId == account.LinkId &&
                row.ProtectedCookies == account.ProtectedCookies)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.ProtectedCookies, secret), ct);
    }

    public async Task<bool> UnlinkAsync(HDFullAccount account, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.HDFullAccounts.Where(row => row.ProfileId == account.ProfileId && row.LinkId == account.LinkId)
            .ExecuteDeleteAsync(ct) == 1;
    }

    public bool TryRestore(HDFullAccount account, Uri origin, CookieContainer target)
    {
        if (account.ProtectedCookies is null)
            return false;
        try
        {
            var payload = Protector(account.ProfileId, origin).Unprotect(account.ProtectedCookies);
            var cookies = JsonSerializer.Deserialize<StoredCookie[]>(payload) ?? [];
            foreach (var item in cookies)
            {
                var cookie = new Cookie(item.Name, item.Value, item.Path) { Secure = item.Secure, HttpOnly = item.HttpOnly };
                if (item.Expires != DateTime.MinValue)
                    cookie.Expires = item.Expires;
                // La sesión de StreamHub está limitada al origen exacto de la cuenta.
                if (!cookie.Expired)
                    target.Add(origin, cookie);
            }
            return target.GetAllCookies().Count > 0;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or CookieException)
        {
            return false;
        }
    }

    private string Protect(int id, Uri origin, CookieContainer jar)
    {
        var cookies = jar.GetAllCookies().Where(cookie => !cookie.Expired)
            .Select(cookie => new StoredCookie(cookie.Name, cookie.Value, cookie.Path, cookie.Expires, cookie.Secure, cookie.HttpOnly));
        return Protector(id, origin).Protect(JsonSerializer.Serialize(cookies));
    }

    private IDataProtector Protector(int id, Uri origin) =>
        protection.CreateProtector("StreamHub.HDFull.Cookies.v1", id.ToString(System.Globalization.CultureInfo.InvariantCulture), origin.AbsoluteUri);

    private sealed record StoredCookie(string Name, string Value, string Path, DateTime Expires, bool Secure, bool HttpOnly);
}
