namespace StreamHub.Services;

public static class AirPlaySource
{
    public static bool CanPlay(PlaybackSource source)
    {
        if (source is not { Mode: PlaybackMode.Direct,
            Url: { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 } address })
            return false;
        if (source.Format is StreamType.Hls or StreamType.Mp4) return true;
        return Path.GetExtension(address.AbsolutePath).ToLowerInvariant() is ".m3u8" or ".mp4" or ".m4v" or ".mov";
    }
}
