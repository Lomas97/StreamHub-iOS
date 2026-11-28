using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;

namespace StreamHub.Services;

public sealed class TmdbRequests
{
    private readonly CancellationToken stopping;
    private readonly ConcurrentDictionary<string, Lazy<Task<object?>>> requests = new();

    public TmdbRequests(IHostApplicationLifetime lifetime) : this(lifetime.ApplicationStopping) { }

    public TmdbRequests(CancellationToken stopping) => this.stopping = stopping;

    public async Task<T?> RunAsync<T>(string key, Func<CancellationToken, Task<T?>> load, CancellationToken ct) where T : class
    {
        ct.ThrowIfCancellationRequested();
        var request = requests.GetOrAdd(key, unused => new Lazy<Task<object?>>(async () =>
        {
            try { return await load(stopping); }
            finally { requests.TryRemove(key, out _); }
        }));
        return (T?)await request.Value.WaitAsync(ct);
    }
}
