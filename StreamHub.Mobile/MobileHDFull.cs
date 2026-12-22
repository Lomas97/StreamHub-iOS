global using IActiveProfileService = StreamHub.Mobile.PhoneProfile;
global using HDFullAccountStore = StreamHub.Mobile.PhoneHDFullStore;
using System.Net;
using System.Text.Json;
using StreamHub.Data;

namespace StreamHub.Mobile;

public sealed class PhoneProfile(LocalState state)
{
    public LocalProfile Current => state.Profile;
    public Task<LocalProfile?> EnsureLoadedAsync(CancellationToken ct) => Task.FromResult<LocalProfile?>(Current);
}

// IDeviceSecrets stores the entire entry in Keychain / Android SecureStorage, outside library sync.
public sealed class PhoneHDFullStore(IDeviceSecrets secrets)
{
    private static string Key(int id) => $"streamhub.hdfull.v1.{id}";
    private sealed record SavedCookie(string Name, string Value, string Path, DateTime Expires, bool HttpOnly);

    public async Task<HDFullAccount?> ReadAsync(int id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var value = await secrets.ReadAsync(Key(id));
        if (string.IsNullOrEmpty(value)) return null;
        var account = JsonSerializer.Deserialize<HDFullAccount>(value);
        return account?.ProfileId == id ? account : null;
    }

    private static string Serialize(CookieContainer jar) => JsonSerializer.Serialize(jar.GetAllCookies()
        .Where(c => !c.Expired).Select(c => new SavedCookie(c.Name, c.Value, c.Path, c.Expires, c.HttpOnly)).ToArray());

    public Task LinkAsync(int id, string username, Uri origin, CookieContainer cookies, CancellationToken ct, bool useOwnAccount = true)
    {
        ct.ThrowIfCancellationRequested();
        return secrets.WriteAsync(Key(id), JsonSerializer.Serialize(new HDFullAccount {
            ProfileId = id, Username = username, Origin = origin.AbsoluteUri,
            LinkId = Guid.NewGuid(), ProtectedCookies = Serialize(cookies), UseOwnAccount = useOwnAccount }));
    }

    public async Task UpdateCookiesAsync(HDFullAccount account, Uri origin, CookieContainer? cookies, CancellationToken ct)
    {
        if ((await ReadAsync(account.ProfileId, ct))?.LinkId != account.LinkId || account.Origin != origin.AbsoluteUri) return;
        account.ProtectedCookies = cookies is null ? null : Serialize(cookies);
        await secrets.WriteAsync(Key(account.ProfileId), JsonSerializer.Serialize(account));
    }

    public async Task<bool> UnlinkAsync(HDFullAccount account, CancellationToken ct)
    {
        if ((await ReadAsync(account.ProfileId, ct))?.LinkId != account.LinkId) return false;
        await secrets.WriteAsync(Key(account.ProfileId), "");
        return true;
    }

    public bool TryRestore(HDFullAccount account, Uri origin, CookieContainer target)
    {
        if (account.ProtectedCookies is null || account.Origin != origin.AbsoluteUri || origin.Scheme != "https") return false;
        try
        {
            foreach (var c in JsonSerializer.Deserialize<SavedCookie[]>(account.ProtectedCookies) ?? [])
            {
                var cookie = new Cookie(c.Name, c.Value, c.Path) { HttpOnly = c.HttpOnly, Secure = true };
                if (c.Expires != DateTime.MinValue) cookie.Expires = c.Expires;
                if (!cookie.Expired) target.Add(origin, cookie);
            }
            return target.Count > 0;
        }
        catch (Exception ex) when (ex is CookieException or JsonException) { return false; }
    }
}
