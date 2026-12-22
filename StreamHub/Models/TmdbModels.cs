using System.Text.Json.Serialization;

namespace StreamHub.Models;

public record TmdbPage<T>(
    [property: JsonPropertyName("page")] int Page,
    [property: JsonPropertyName("results")] List<T> Results,
    [property: JsonPropertyName("total_pages")] int TotalPages,
    [property: JsonPropertyName("total_results")] int TotalResults)
{
    public static TmdbPage<T> Empty { get; } = new(1, [], 0, 0);

    /// <summary>Título que StreamHub ha buscado en lugar de lo escrito («Mostrando resultados de …»).</summary>
    [JsonIgnore] public string? Correction { get; init; }
}

public class MediaSummary
{
    [JsonPropertyName("adult")] public bool Adult { get; set; }
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("media_type")] public string? MediaType { get; set; }
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("overview")] public string? Overview { get; set; }
    [JsonPropertyName("poster_path")] public string? PosterPath { get; set; }
    [JsonPropertyName("backdrop_path")] public string? BackdropPath { get; set; }
    [JsonPropertyName("profile_path")] public string? ProfilePath { get; set; }
    [JsonPropertyName("release_date")] public string? ReleaseDate { get; set; }
    [JsonPropertyName("first_air_date")] public string? FirstAirDate { get; set; }
    [JsonPropertyName("vote_average")] public double VoteAverage { get; set; }
    [JsonPropertyName("popularity")] public double Popularity { get; set; }
    [JsonPropertyName("genre_ids")] public List<int>? GenreIds { get; set; }

    [JsonPropertyName("original_title")] public string? OriginalTitle { get; set; }
    [JsonPropertyName("original_name")] public string? OriginalName { get; set; }

    /// <summary>Ficha vacía de TMDb (sin cartel, fondo, nota ni sinopsis); en búsquedas suele ser una copia de otro título.</summary>
    public static bool IsEmptyEntry(MediaSummary item) =>
        string.IsNullOrWhiteSpace(item.PosterPath) && string.IsNullOrWhiteSpace(item.BackdropPath) &&
        item.VoteAverage <= 0 && string.IsNullOrWhiteSpace(item.Overview);
    [JsonPropertyName("original_language")] public string? OriginalLanguage { get; set; }

    public string DisplayTitle => Title ?? Name ?? string.Empty;
    public string? DisplayDate => ReleaseDate ?? FirstAirDate;
}

public class Genre
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
}

public class CastMember
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("job")] public string? Job { get; set; }
    [JsonPropertyName("character")] public string? Character { get; set; }
    [JsonPropertyName("profile_path")] public string? ProfilePath { get; set; }
}

public class Credits
{
    [JsonPropertyName("cast")] public List<CastMember> Cast { get; set; } = [];
    [JsonPropertyName("crew")] public List<CastMember> Crew { get; set; } = [];
}

public class SeasonSummary
{
    [JsonPropertyName("season_number")] public int SeasonNumber { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("episode_count")] public int EpisodeCount { get; set; }
    [JsonPropertyName("poster_path")] public string? PosterPath { get; set; }
}

public class EpisodeSummary
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("episode_number")] public int EpisodeNumber { get; set; }
    [JsonPropertyName("season_number")] public int SeasonNumber { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("overview")] public string? Overview { get; set; }
    [JsonPropertyName("still_path")] public string? StillPath { get; set; }
    [JsonPropertyName("runtime")] public int? Runtime { get; set; }
    [JsonPropertyName("air_date")] public string? AirDate { get; set; }
    [JsonPropertyName("vote_average")] public double VoteAverage { get; set; }
}

public class SeasonDetail
{
    [JsonPropertyName("season_number")] public int SeasonNumber { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("episodes")] public List<EpisodeSummary> Episodes { get; set; } = [];
}

public class MediaDetail : MediaSummary
{
    [JsonPropertyName("release_dates")] public RegionalCertifications? ReleaseCertifications { get; set; }
    [JsonPropertyName("content_ratings")] public RegionalRatings? ContentRatings { get; set; }
    [JsonPropertyName("belongs_to_collection")] public CollectionSummary? Collection { get; set; }
    [JsonPropertyName("imdb_id")] public string? ImdbId { get; set; }
    [JsonPropertyName("external_ids")] public MediaExternalIds? ExternalIds { get; set; }
    [JsonPropertyName("genres")] public List<Genre> Genres { get; set; } = [];
    [JsonPropertyName("runtime")] public int? Runtime { get; set; }
    [JsonPropertyName("tagline")] public string? Tagline { get; set; }
    [JsonPropertyName("number_of_seasons")] public int? NumberOfSeasons { get; set; }
    [JsonPropertyName("seasons")] public List<SeasonSummary>? Seasons { get; set; }
    [JsonPropertyName("credits")] public Credits? Credits { get; set; }
    [JsonPropertyName("last_episode_to_air")] public EpisodeSummary? LastEpisodeToAir { get; set; }
    [JsonPropertyName("next_episode_to_air")] public EpisodeSummary? NextEpisodeToAir { get; set; }
}

public sealed record MediaExternalIds([property: JsonPropertyName("imdb_id")] string? ImdbId);
public sealed record RegionalCertifications(List<CertificationRegion> Results);
public sealed record CertificationRegion([property: JsonPropertyName("iso_3166_1")] string Region,
    [property: JsonPropertyName("release_dates")] List<ReleaseRating> Dates);
public sealed record ReleaseRating([property: JsonPropertyName("certification")] string Certification);
public sealed record RegionalRatings(List<ContentRating> Results);
public sealed record ContentRating([property: JsonPropertyName("iso_3166_1")] string Region, string Rating);

public sealed class CollectionSummary : MediaSummary
{
    [JsonPropertyName("parts")] public List<MediaSummary> Parts { get; set; } = [];
}

public sealed class PersonDetail : MediaSummary
{
    [JsonPropertyName("biography")] public string? Biography { get; set; }
    [JsonPropertyName("combined_credits")] public Filmography? Filmography { get; set; }
}

public sealed class Filmography
{
    [JsonPropertyName("cast")] public List<MediaSummary> Cast { get; set; } = [];
    [JsonPropertyName("crew")] public List<MediaSummary> Crew { get; set; } = [];
}

public class WatchProvider
{
    [JsonPropertyName("provider_id")] public int ProviderId { get; set; }
    [JsonPropertyName("provider_name")] public string ProviderName { get; set; } = string.Empty;
    [JsonPropertyName("logo_path")] public string? LogoPath { get; set; }
    [JsonPropertyName("display_priority")] public int? DisplayPriority { get; set; }
}

public class RegionProviders
{
    [JsonPropertyName("link")] public string? Link { get; set; }
    [JsonPropertyName("flatrate")] public List<WatchProvider>? Flatrate { get; set; }
    [JsonPropertyName("rent")] public List<WatchProvider>? Rent { get; set; }
    [JsonPropertyName("buy")] public List<WatchProvider>? Buy { get; set; }
}

public class WatchProvidersResponse
{
    [JsonPropertyName("results")] public Dictionary<string, RegionProviders> Results { get; set; } = [];
}

public class Video
{
    [JsonPropertyName("key")] public string Key { get; set; } = string.Empty;
    [JsonPropertyName("site")] public string Site { get; set; } = string.Empty;
    [JsonPropertyName("type")] public string Type { get; set; } = string.Empty;
}

public class VideosResponse
{
    [JsonPropertyName("results")] public List<Video> Results { get; set; } = [];
}

public class ImageConfiguration
{
    [JsonPropertyName("secure_base_url")] public string SecureBaseUrl { get; set; } = "https://image.tmdb.org/t/p/";
}

public class TmdbConfiguration
{
    [JsonPropertyName("images")] public ImageConfiguration Images { get; set; } = new();
}
