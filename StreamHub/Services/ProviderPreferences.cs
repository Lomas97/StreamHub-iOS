using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using Microsoft.JSInterop;

namespace StreamHub.Services;

public sealed record ProviderPreference(string Id, bool Enabled = true);

public sealed class ProviderPreferences(ProtectedLocalStorage storage)
{
    private static string Key(int profileId) => $"streamhub.providers.v2.{profileId}";

    public async Task<ProviderPreference[]> GetAsync(int profileId)
    {
        if (profileId <= 0) return [];
        try
        {
            var current = await storage.GetAsync<ProviderPreference[]>(Key(profileId));
            if (current.Success) return current.Value ?? [];

            // En la versión anterior "vivarium" identificaba solo al proveedor directo.
            var previous = (await storage.GetAsync<ProviderPreference[]>($"streamhub.providers.{profileId}")).Value ?? [];
            return previous.Select(item => item.Id == VivariumEmbedSource.ProviderId
                ? item with { Id = VivariumMovieSource.ProviderId } : item).ToArray();
        }
        catch (Exception ex) when (ex is JSException or CryptographicException or JsonException) { return []; }
    }

    public ValueTask SetAsync(int profileId, IReadOnlyList<ProviderPreference> providers) =>
        storage.SetAsync(Key(profileId), providers);

    internal static bool Allows(IReadOnlyList<ProviderPreference> preferences, string id) =>
        preferences.FirstOrDefault(entry => entry.Id == id)?.Enabled ?? true;

    public static IEnumerable<IMediaSourceProvider> Order(
        IEnumerable<IMediaSourceProvider> providers, IReadOnlyList<ProviderPreference> preferences,
        RemoteConfiguration? remote = null)
    {
        var ids = preferences.Select((entry, index) => (entry, index))
            .GroupBy(pair => pair.entry.Id).ToDictionary(group => group.Key, group => group.First());
        return providers.Select(provider => (Provider: provider, Policy: remote?.For(provider.Id)))
            .Where(item =>
            {
                bool? enabled = ids.TryGetValue(item.Provider.Id, out var pair) ? pair.entry.Enabled : null;
                return remote?.IsAvailable(item.Policy, item.Provider.EnabledByDefault, enabled)
                    ?? enabled ?? item.Provider.EnabledByDefault;
            })
            .OrderBy(item => ids.TryGetValue(item.Provider.Id, out var pair) ? pair.index : int.MaxValue)
            .ThenBy(item => item.Policy?.Priority ?? int.MaxValue)
            .Select(item => item.Provider);
    }
}

public sealed record ProviderMeasurement(long Attempts, long Successes, long Failures, double AverageMilliseconds, DateTimeOffset LastAttempt);

public sealed class ProviderMeasurements
{
    private readonly ConcurrentDictionary<string, ProviderMeasurement> measurements = new();
    private readonly ConcurrentDictionary<string, (int Failures, DateTimeOffset RetryAfter)> transportFailures = new();
    internal SemaphoreSlim SearchSlots { get; } = new(5);

    public ProviderMeasurement? Get(string id) => measurements.GetValueOrDefault(id);
    internal bool IsCoolingDown(string id) => transportFailures.TryGetValue(id, out var state) &&
        state.RetryAfter > DateTimeOffset.UtcNow;

    public void Observe(string id, bool found, bool failed, TimeSpan elapsed, bool transientFailure = false)
    {
        var ms = elapsed.TotalMilliseconds;
        var now = DateTimeOffset.UtcNow;
        measurements.AddOrUpdate(id, new ProviderMeasurement(1, found ? 1 : 0, failed ? 1 : 0, ms, now), (_, previous) =>
            new(previous.Attempts + 1, previous.Successes + (found ? 1 : 0), previous.Failures + (failed ? 1 : 0),
                previous.AverageMilliseconds + (ms - previous.AverageMilliseconds) / (previous.Attempts + 1), now));
        if (transientFailure)
            transportFailures.AddOrUpdate(id, (1, DateTimeOffset.MinValue), (_, previous) =>
            {
                var count = previous.Failures >= 3 ? 1 : previous.Failures + 1;
                return (count, count >= 3 ? now.AddSeconds(30) : DateTimeOffset.MinValue);
            });
        else if (!failed)
            transportFailures.TryRemove(id, out _);
    }
}
