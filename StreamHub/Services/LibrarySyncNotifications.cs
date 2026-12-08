namespace StreamHub.Services;

public sealed class LibrarySyncNotifications
{
    internal event Action<int>? Changed;
    internal event Action<int>? ProfileChanged;
    internal void Publish(int profile) => Changed?.Invoke(profile);
    internal void PublishProfile(int profile) => ProfileChanged?.Invoke(profile);
}
