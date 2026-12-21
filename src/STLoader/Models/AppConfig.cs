using System.Text.Json.Serialization;

namespace STLoader.Models;

public enum ThemePreference
{
    SystemDefault = 0,
    Dark = 1,
    Light = 2
}

public enum InjectionEngineMode
{
    BuiltInPrimary = 0,
    SteamToolsFallback = 1
}

/// <summary>
/// Application configuration loaded from config.json.
/// </summary>
public sealed class AppConfig
{
    public string SteamPath { get; set; } = string.Empty;
    public string DownloadDir { get; set; } = "lua-scripts";
    public string CacheDir { get; set; } = "cache";
    public string BackupDir { get; set; } = "backups";
    public string LogDir { get; set; } = "logs";

    public ThemePreference Theme { get; set; } = ThemePreference.SystemDefault;
    public InjectionEngineMode InjectionMode { get; set; } = InjectionEngineMode.SteamToolsFallback;
    public string BackgroundStyle { get; set; } = "Waves";
    public string LastSettingsSection { get; set; } = "General";
    public bool ShowNsfwContent { get; set; } = false;
    public bool AutoUpdateFromRepo { get; set; } = false;
    public bool ShowUpdateToastNotifications { get; set; } = true;
    public string UpdateRepo { get; set; } = "KHILVANSH/STLoader";
    public string FeedbackEndpointUrl { get; set; } = "https://stloader-feedback.stloader.workers.dev";
    public bool PrerequisitesChecked { get; set; } = false;

    public int ConnectTimeoutSeconds { get; set; } = 12;
    public int RequestTimeoutSeconds { get; set; } = 20;
    public int MaxRetries { get; set; } = 2;
    public int RetryBaseDelayMs { get; set; } = 350;
    public int SearchDebounceMs { get; set; } = 1100;
    public int SearchCacheTtlMinutes { get; set; } = 1440;
    public int ArtifactProbeCacheTtlMinutes { get; set; } = 360;
    public int MetadataCacheTtlMinutes { get; set; } = 1440;

    public string UserAgent { get; set; } =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";

    public SourceUrlConfig SourceUrls { get; set; } = new();
    public CloudBackupConfig CloudBackup { get; set; } = new();

    [JsonIgnore]
    public string ConfigFilePath { get; set; } = string.Empty;
}

/// <summary>
/// Configurable search, category, poster, trailer, and artifact endpoints.
/// </summary>
public sealed class SourceUrlConfig
{
    public string SteamStoreSearch { get; set; } =
        "https://store.steampowered.com/api/storesearch/?term={query}&l=english&cc=US";

    public string SteamCategorySearch { get; set; } =
        "https://store.steampowered.com/search/results/?tags={tagId}&category1=998&json=1";

    public string SteamAppDetails { get; set; } =
        "https://store.steampowered.com/api/appdetails?appids={appId}";

    public string SteamFeaturedCategories { get; set; } =
        "https://store.steampowered.com/api/featuredcategories/?cc=US&l=english";

    public string SteamToolsSiteSearch { get; set; } =
        "https://steamtools.site/search?query={query}";

    public string SteamToolsSiteDownload { get; set; } =
        "https://steamtools.site/download";

    public string SteamDbSearch { get; set; } =
        "https://steamdb.info/search/?a=app&q={query}";

    public string SteamDbApp { get; set; } =
        "https://steamdb.info/app/{appId}/";

    public string PosterPrimary { get; set; } =
        "https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900.jpg";

    public string PosterFallback { get; set; } =
        "https://cdn.akamai.steamstatic.com/steam/apps/{appId}/library_600x900.jpg";

    public string ManifestHubRawBase { get; set; } =
        "https://raw.githubusercontent.com/steamtoolsapp/ManifestHub/{appId}/";

    public string ManifestHubTreeApi { get; set; } =
        "https://api.github.com/repos/steamtoolsapp/ManifestHub/git/trees/{appId}";

    public List<string> ArtifactZips { get; set; } =
    [
        "https://raw.githubusercontent.com/skyflarefox/Skyapi/refs/heads/main/{appId}.zip",
        "https://raw.githubusercontent.com/sushi-dev55-alt/sushitools-games-repo-alt/refs/heads/main/{appId}.zip",
        "https://raw.githubusercontent.com/SteamAutoCracks/ManifestHub/{appId}/{appId}.lua"
    ];
}

/// <summary>
/// Optional cloud storage settings for backing up and restoring Steam save data and achievements.
/// </summary>
public sealed class CloudBackupConfig
{
    public bool AutoBackupSavesToCloud { get; set; } = false;
    public string Provider { get; set; } = "Auto";
    public string SyncFolder { get; set; } = string.Empty;
    public string RcloneRemote { get; set; } = string.Empty;
    public bool IncludeSaves { get; set; } = true;
    public bool IncludeAchievements { get; set; } = true;
    public bool IncludeLuaScript { get; set; } = true;
    public Dictionary<int, LoadedAppCloudRule> PerAppRules { get; set; } = [];
}

/// <summary>
/// Per-game cloud sync preferences shown in the Loaded tab.
/// </summary>
public sealed class LoadedAppCloudRule
{
    public bool SyncSaves { get; set; } = true;
    public bool SyncAchievements { get; set; } = true;
    public bool SyncFiles { get; set; } = true;
}
