namespace StreamHub.Services;

internal sealed class RemoteConfigurationWorker(RemoteConfiguration remote) : BackgroundService
{
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await base.StartAsync(cancellationToken);
        var cacheReady = remote.WaitForInitialServiceCacheAsync(cancellationToken);
        var completed = await Task.WhenAny(cacheReady, ExecuteTask!);
        await completed;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do { await remote.RefreshAsync(stoppingToken); }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
