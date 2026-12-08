namespace StreamHub.Services;

public static class CastMediaSource
{
    public static string? ContentType(Uri address, StreamType? format)
    {
        if (address is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 })
            return null;
        if (format is StreamType.Hls) return "application/vnd.apple.mpegurl";
        if (format is StreamType.Mp4) return "video/mp4";
        return Path.GetExtension(address.AbsolutePath).ToLowerInvariant() switch
        {
            ".m3u8" => "application/vnd.apple.mpegurl",
            ".mp4" => "video/mp4",
            _ => null
        };
    }
}
