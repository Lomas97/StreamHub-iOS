using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace StreamHub.Services;

internal sealed class LibrarySyncWorker(LibrarySyncLinks links, LibrarySyncLocalStore local,
    ILogger<LibrarySyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retries = new Dictionary<int, (string? Stamp, int Failures, DateTimeOffset Until)>();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            LibrarySyncLinks.Link[] configured;
            try { configured = await links.ReadAsync(stoppingToken); }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
                logger.LogDebug("No se pudieron leer los vínculos de biblioteca.");
                continue;
            }
            foreach (var link in configured)
            {
                var retry = retries.GetValueOrDefault(link.Profile);
                if (retry.Stamp == link.Stamp && retry.Until > DateTimeOffset.UtcNow) continue;
                var result = await ExchangeAsync(link, stoppingToken);
                links.Record(link, result);
                if (result)
                    retries.Remove(link.Profile);
                else
                {
                    var failures = retry.Stamp == link.Stamp ? Math.Min(4, retry.Failures + 1) : 1;
                    retries[link.Profile] = (link.Stamp, failures, DateTimeOffset.UtcNow.AddSeconds(15 * (1 << (failures - 1))));
                }
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task<bool> ExchangeAsync(LibrarySyncLinks.Link link, CancellationToken ct)
    {
        using var client = LibrarySyncTransport.Create(link.Pairing.Fingerprint, TimeSpan.FromSeconds(5));
        return await ExchangeAsync(link, client, ct);
    }

    internal async Task<bool> ExchangeAsync(LibrarySyncLinks.Link link, HttpClient client, CancellationToken ct)
    {
        try
        {
            var pairing = link.Pairing;
            if (pairing.Credential.Split('.') is not [var remoteProfile, var token]) return false;
            var sent = await local.CaptureAsync(link.Profile, remoteProfile, ct);
            if (sent is null || sent.LinkStamp != link.Stamp) return false;
            using var request = LibrarySyncTransport.Request(pairing.Address, remoteProfile, token, sent.Changes);
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return false;
            var received = await response.Content.ReadFromJsonAsync<LibrarySyncSnapshot>(cancellationToken: ct);
            return LibrarySyncTransport.ValidSnapshot(received, remoteProfile) &&
                LibrarySyncRules.RestoreConfirmedAvatar(received!, sent.Sent.Avatar) is { } confirmed &&
                await local.AcceptAsync(sent, confirmed, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or
            OperationCanceledException or IOException or JsonException or InvalidOperationException or DbUpdateException
            or Microsoft.Data.Sqlite.SqliteException)
        {
            logger.LogDebug("Sincronización pendiente para perfil local {ProfileId}.", link.Profile);
            return false;
        }
    }
}
