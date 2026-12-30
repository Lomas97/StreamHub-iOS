namespace StreamHub.Data;

public static class MediaTypes
{
    public const string Movie = "movie";
    public const string Tv = "tv";
}

public class Profile
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string AvatarKey { get; set; } = "avatar1";
    public string? AvatarImage { get; set; }
    public string Language { get; set; } = "es-ES";
    public string Region { get; set; } = "ES";
    public string? PreferredPlaybackLanguage { get; set; }
    public string SyncId { get; set; } = Guid.NewGuid().ToString("N");
    [System.Text.Json.Serialization.JsonIgnore]
    public string? SyncBaselineJson { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? SyncClientLink { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ExperienceJson { get; set; }

    public List<UserProvider> Providers { get; set; } = [];
    public List<WatchlistItem> Watchlist { get; set; } = [];
    public List<Favorite> Favorites { get; set; } = [];
    public List<WatchProgress> Progress { get; set; } = [];
}

public class UserProvider
{
    public int ProfileId { get; set; }
    public Profile? Profile { get; set; }
    public int ProviderId { get; set; }
    public string ProviderName { get; set; } = string.Empty;
}

public class WatchlistItem
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public Profile? Profile { get; set; }
    public int TmdbId { get; set; }
    public string MediaType { get; set; } = MediaTypes.Movie;
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}

public class Favorite
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public Profile? Profile { get; set; }
    public int TmdbId { get; set; }
    public string MediaType { get; set; } = MediaTypes.Movie;
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}

public class WatchProgress
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public Profile? Profile { get; set; }
    public int TmdbId { get; set; }
    public string MediaType { get; set; } = MediaTypes.Movie;
    public int SeasonNumber { get; set; }
    public int EpisodeNumber { get; set; }
    public bool Watched { get; set; }
    public double PositionPercent { get; set; }
    public double? PositionSeconds { get; set; }
    public double? DurationSeconds { get; set; }
    public bool HiddenFromContinue { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ResetAt { get; set; }
}

public class HDFullAccount
{
    public int ProfileId { get; set; }
    public string Username { get; set; } = "";
    public string Origin { get; set; } = "";
    public string? ProtectedCookies { get; set; }
    public bool UseOwnAccount { get; set; }
    public Guid LinkId { get; set; }
}
public sealed class PersonalList
{
    public string SyncId { get; set; } = Guid.NewGuid().ToString("N");
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string ItemsJson { get; set; } = "[]";
}
public sealed class PlaybackSession
{
    public string Id { get; set; } = "";
    public int ProfileId { get; set; }
    public int TmdbId { get; set; }
    public string MediaType { get; set; } = "";
    public int SeasonNumber { get; set; }
    public int EpisodeNumber { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime LastActivity { get; set; }
    public double EffectiveSeconds { get; set; }
    public bool Completed { get; set; }
    public bool Deleted { get; set; }
}

public sealed class SeriesFollow
{
    public int ProfileId { get; set; }
    public int TmdbId { get; set; }
    public bool Following { get; set; }
}

public sealed class NotificationReceipt
{
    public int ProfileId { get; set; }
    public string NotificationId { get; set; } = "";
}
