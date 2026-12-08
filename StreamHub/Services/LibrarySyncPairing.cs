using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreamHub.Services;

internal static class LibrarySyncPairing
{
    internal static string Issue(string settings, string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("Perfil no válido.");
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        using var access = new FileStream(settings + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var root = File.Exists(settings) ? JsonNode.Parse(File.ReadAllText(settings)) as JsonObject : new JsonObject();
        if (root is null) throw new InvalidOperationException("La configuración de sincronización no es válida.");
        var sync = root["Sync"] as JsonObject;
        if (sync is null) root["Sync"] = sync = new JsonObject();
        sync["Enabled"] = true;
        var profiles = sync["Profiles"] as JsonObject;
        if (profiles is null) sync["Profiles"] = profiles = new JsonObject();
        profiles[id] = new JsonObject
        {
                ["KeySha256"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token)))
        };
        var temporary = settings + ".new";
        File.WriteAllText(temporary, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, settings, overwrite: true);
        return $"{id}.{token}";
    }
}
