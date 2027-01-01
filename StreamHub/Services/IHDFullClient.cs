using StreamHub.Models;

namespace StreamHub.Services;

public interface IHDFullClient
{
    Task<HDFullAccountStatus?> GetAccountAsync(CancellationToken ct = default);
    Task SignInAsync(string username, string password, CancellationToken ct = default, string? loginHost = null);
    Task SignOutAsync(CancellationToken ct = default);

    Task<IReadOnlyList<HDFullMatch>> SearchAsync(
        string title, string? year, string mediaType, string? originalTitle = null, CancellationToken ct = default,
        IReadOnlyList<string>? alternateTitles = null, string? imdbId = null);

    Task<HDFullPlayback> ResolvePlaybackAsync(string? url, int? season, int? episode, CancellationToken ct = default);
}
