namespace StreamHub.Services;

public sealed record CuevanaLocalDiagnostics(bool Enabled, bool HDFullEnabled = false)
{
    internal bool CanTest(PlaybackSource source) => source.Mode == PlaybackMode.Embed &&
        source.Sandbox && source.Url is { IsAbsoluteUri: true } url &&
        (source.FromCuevana
            ? Enabled && CuevanaLinkResolver.TryPlayer(url.AbsoluteUri, out _)
            : HDFullEnabled && EmbedDiagnostics.IsProbeUrl(url) && EmbedDiagnostics.Hosts.Contains(url.IdnHost));
}
