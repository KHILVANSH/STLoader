namespace STLoader.Models;

public enum MatchKind
{
    ExactAppId = 0,
    ExactTitle = 1,
    PrefixTitle = 2,
    SubstringTitle = 3,
    Fuzzy = 4
}

public enum SortMode
{
    Relevance = 0,
    Top = 1,
    Newest = 2,
    Random = 3
}

public enum ViewTabMode
{
    Search = 0,
    Categories = 1,
    History = 2,
    Loaded = 3,
    Settings = 4
}

public enum MediaItemKind
{
    Video = 0,
    Screenshot = 1
}

/// <summary>
/// A video trailer or screenshot entry for Steam-style media carousel preview.
/// </summary>
public sealed class GameMediaItem
{
    public MediaItemKind Kind { get; set; }
    public string Title { get; set; } = string.Empty;
    public string ThumbnailUrl { get; set; } = string.Empty;
    public string MediaUrl { get; set; } = string.Empty;
    public bool IsVideo => Kind == MediaItemKind.Video;
    public string BadgeText => IsVideo ? "VIDEO" : "IMG";
}

/// <summary>
/// Curated category card for the Search By Category view.
/// </summary>
public sealed class CategoryDefinition
{
    public required int TagId { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required int PreviewAppId { get; init; }
    public bool IsNsfwCategory { get; init; }
    public string PreviewImageUrl => PreviewAppId > 0
        ? $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{PreviewAppId}/header.jpg"
        : string.Empty;
}

/// <summary>
/// Represents a Steam game candidate returned from cache or remote sources.
/// </summary>
public sealed class GameResult
{
    public int AppId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string NormalizedTitle { get; set; } = string.Empty;
    public string PosterUrl { get; set; } = string.Empty;
    public string? FallbackPosterUrl { get; set; }
    public string? StoreTinyImageUrl { get; set; }
    public string? HeaderImageUrl { get; set; }
    public bool? HasLua { get; set; }
    public bool? HasManifest { get; set; }
    public bool IsInstalledInSteam { get; set; }
    public bool IsNsfw { get; set; }
    public MatchKind MatchKind { get; set; } = MatchKind.Fuzzy;
    public int MatchScore { get; set; }
    public int PopularityRank { get; set; }
    public int RecommendationsCount { get; set; }
    public int MetacriticScore { get; set; }
    public DateTimeOffset? ReleaseDateUtc { get; set; }
    public string? ReleaseDateText { get; set; }
    public string? TrailerUrl { get; set; }
    public string? TrailerThumbnailUrl { get; set; }
    public string? TrailerTitle { get; set; }
    public List<GameMediaItem> MediaItems { get; set; } = [];
    public List<string> Sources { get; set; } = [];
    public DateTimeOffset CachedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Cached availability probe result for an AppID's lua/manifest artifacts.
/// </summary>
public sealed class ArtifactAvailability
{
    public int AppId { get; set; }
    public bool HasLua { get; set; }
    public bool HasManifest { get; set; }
    public string SourceHint { get; set; } = string.Empty;
    public DateTimeOffset CheckedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Cached Steam Store metadata (release date, review/metacritic metrics, header art, NSFW descriptors, trailers, screenshots).
/// </summary>
public sealed class GameMetadata
{
    public int AppId { get; set; }
    public string? Title { get; set; }
    public string? HeaderImageUrl { get; set; }
    public string? ReleaseDateText { get; set; }
    public DateTimeOffset? ReleaseDateUtc { get; set; }
    public int RecommendationsCount { get; set; }
    public int MetacriticScore { get; set; }
    public int RequiredAge { get; set; }
    public List<int> ContentDescriptorIds { get; set; } = [];
    public string? ContentDescriptorNotes { get; set; }
    public bool IsNsfw { get; set; }
    public string? TrailerUrl { get; set; }
    public string? TrailerThumbnailUrl { get; set; }
    public string? TrailerTitle { get; set; }
    public List<GameMediaItem> MediaItems { get; set; } = [];
    public DateTimeOffset FetchedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
