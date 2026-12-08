using System.Text.Json;

namespace StreamHub.Services;

public sealed class AlfaProviderCatalog(IWebHostEnvironment environment)
{
    public IReadOnlyList<ProviderEntry> Entries { get; } = Load(environment.ContentRootPath);
    public IReadOnlyList<StreamingProviderEntry> StreamingEntries { get; } = LoadStreaming(environment.ContentRootPath);
    public IReadOnlyList<DirectoryProviderEntry> DirectoryEntries { get; } = LoadDirectory(environment.ContentRootPath);

    internal static IReadOnlyList<ProviderEntry> Load(string root) => Read(root).Providers;
    internal static IReadOnlyList<StreamingProviderEntry> LoadStreaming(string root) => Read(root).StreamingProviders ?? [];

    internal static IReadOnlyList<DirectoryProviderEntry> LoadDirectory(string root)
    {
        var file = Path.Combine(root, "Data", "PROVIDERS_PROGRESS.json");
        if (!File.Exists(file)) file = Path.Combine(root, "..", "PROVIDERS_PROGRESS.json");
        using var stream = File.OpenRead(file);
        return JsonSerializer.Deserialize<DirectoryFile>(stream, JsonSerializerOptions.Web)?.Providers
            ?? throw new InvalidDataException("No se pudo leer el inventario de proveedores.");
    }

    private static CatalogFile Read(string root)
    {
        using var stream = File.OpenRead(Path.Combine(root, "Data", "providers.json"));
        return JsonSerializer.Deserialize<CatalogFile>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("No se pudo leer el catálogo de Alfa.");
    }

    private sealed record CatalogFile(ProviderEntry[] Providers, StreamingProviderEntry[]? StreamingProviders);
    private sealed record DirectoryFile(DirectoryProviderEntry[] Providers);
}

public sealed record DirectoryProviderEntry(string Name, Uri Url, string Status, string[] Announced, Uri[] Alternatives,
    int? StatusCode, int? LatencyMs, string? ConnectionError, DateOnly? CheckedDate, string? TechnicalLimits);

public sealed record ProviderEntry(string Id, string Name, bool Active, bool Adult,
    string[] Categories, string[] Languages, string IntegrationStatus);

public sealed record StreamingProviderEntry(string Id, string Name, string[] Alternatives,
    string? Domain, string[] Mirrors, string[] RelatedDomains, string? EmbedDomain, string? Documentation,
    string Status, string Availability, string Reason, DateTimeOffset? CheckedAt, string AnnouncedQuality,
    string[] AnnouncedCapabilities, string[]? VerifiedCapabilities, string? VerifiedQuality,
    bool? Movies, bool? Series, bool? MultipleAudio, bool? ExternalSubtitles, bool Disabled = false);
