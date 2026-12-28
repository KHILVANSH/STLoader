using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Loads/saves config.json, auto-detects Steam installation from the Windows Registry,
/// and falls back to %LocalAppData%\STLoader when the executable folder is read-only.
/// </summary>
public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static readonly string[] WorkspaceSubfolders =
    [
        "cloud-saves",
        "achievements",
        "lua-scripts",
        "backups",
        "logs",
        "themes",
        "crashlogs",
        "cache"
    ];

    public string BaseDirectory { get; }
    public string WritableDataDirectory { get; }

    public ConfigService(string? baseDirectory = null, string? documentsWorkspaceOverride = null)
    {
        BaseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(baseDirectory);

        if (!string.IsNullOrWhiteSpace(documentsWorkspaceOverride))
        {
            WritableDataDirectory = Path.GetFullPath(documentsWorkspaceOverride);
        }
        else if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            var docsRoot = GetDefaultDocumentsWorkspace();
            WritableDataDirectory = IsDirectoryWritable(docsRoot)
                ? docsRoot
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "STLoader");
        }
        else
        {
            WritableDataDirectory = IsDirectoryWritable(BaseDirectory)
                ? BaseDirectory
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "STLoader");
        }

        EnsureWorkspaceTree();

        if (!string.Equals(BaseDirectory.TrimEnd('\\'), WritableDataDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            MigrateLegacyDataIdempotently(BaseDirectory, WritableDataDirectory);
        }
    }

    public static string GetDefaultDocumentsWorkspace()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(docs))
            docs = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(docs, "STLoader");
    }

    public void EnsureWorkspaceTree()
    {
        try
        {
            Directory.CreateDirectory(WritableDataDirectory);
            foreach (var sub in WorkspaceSubfolders)
                Directory.CreateDirectory(Path.Combine(WritableDataDirectory, sub));
        }
        catch
        {
            // Keep running even if a subfolder is read-only.
        }
    }

    /// <summary>
    /// Idempotently copies existing portable data/config from the legacy executable folder
    /// into the Documents\STLoader structure without overwriting already-migrated files.
    /// </summary>
    public static int MigrateLegacyDataIdempotently(string sourceRoot, string targetRoot)
    {
        if (string.IsNullOrWhiteSpace(sourceRoot) || string.IsNullOrWhiteSpace(targetRoot) ||
            string.Equals(sourceRoot.TrimEnd('\\'), targetRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(sourceRoot))
        {
            return 0;
        }

        var copied = 0;
        copied += CopyFileIfMissing(Path.Combine(sourceRoot, "config.json"), Path.Combine(targetRoot, "config.json"));

        (string SrcSub, string DstSub)[] folderMappings =
        [
            ("downloads", "lua-scripts"),
            ("lua-scripts", "lua-scripts"),
            ("backups", "backups"),
            ("logs", "logs"),
            ("crashlogs", "crashlogs"),
            ("cache", "cache"),
            ("themes", "themes"),
            ("cloud-saves", "cloud-saves"),
            ("achievements", "achievements")
        ];

        foreach (var (srcSub, dstSub) in folderMappings)
        {
            var srcDir = Path.Combine(sourceRoot, srcSub);
            if (!Directory.Exists(srcDir))
                continue;

            var dstDir = Path.Combine(targetRoot, dstSub);
            copied += CopyDirectoryMissingFiles(srcDir, dstDir);
        }

        return copied;
    }

    private static int CopyDirectoryMissingFiles(string srcDir, string dstDir)
    {
        var count = 0;
        try
        {
            Directory.CreateDirectory(dstDir);
            foreach (var file in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(srcDir, file);
                var target = Path.Combine(dstDir, rel);
                count += CopyFileIfMissing(file, target);
            }
        }
        catch
        {
            // Skip inaccessible legacy folders.
        }
        return count;
    }

    private static int CopyFileIfMissing(string srcFile, string dstFile)
    {
        try
        {
            if (!File.Exists(srcFile) || File.Exists(dstFile))
                return 0;

            var dir = Path.GetDirectoryName(dstFile);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.Copy(srcFile, dstFile, overwrite: false);
            return 1;
        }
        catch
        {
            return 0;
        }
    }

    public AppConfig LoadOrCreate()
    {
        var configPath = Path.Combine(WritableDataDirectory, "config.json");
        var legacyBaseConfig = Path.Combine(BaseDirectory, "config.json");
        var defaultCopyPath = Path.Combine(BaseDirectory, "config.default.json");

        AppConfig? config = null;

        if (File.Exists(configPath))
        {
            config = TryReadConfig(configPath);
        }
        else if (File.Exists(legacyBaseConfig))
        {
            config = TryReadConfig(legacyBaseConfig);
        }
        else if (File.Exists(defaultCopyPath))
        {
            config = TryReadConfig(defaultCopyPath);
        }

        config ??= new AppConfig();
        config.SourceUrls ??= new SourceUrlConfig();
        config.SourceUrls.ArtifactZips ??= [];
        PruneDeadDefaultMirrors(config.SourceUrls.ArtifactZips);
        config.CloudBackup ??= new CloudBackupConfig();
        config.CloudBackup.PerAppRules ??= [];
        config.ConfigFilePath = configPath;

        if (string.IsNullOrWhiteSpace(config.DownloadDir) ||
            string.Equals(config.DownloadDir, "downloads", StringComparison.OrdinalIgnoreCase))
        {
            config.DownloadDir = "lua-scripts";
        }

        if (string.IsNullOrWhiteSpace(config.CloudBackup.SyncFolder))
        {
            config.CloudBackup.SyncFolder = Path.Combine(WritableDataDirectory, "cloud-saves");
        }

        if (string.IsNullOrWhiteSpace(config.SteamPath) || !Directory.Exists(config.SteamPath))
        {
            var detected = DetectSteamPath();
            if (!string.IsNullOrWhiteSpace(detected))
            {
                config.SteamPath = detected;
            }
            else if (string.IsNullOrWhiteSpace(config.SteamPath))
            {
                config.SteamPath = @"C:\Program Files (x86)\Steam";
            }
        }
        else
        {
            config.SteamPath = NormalizePath(config.SteamPath);
        }

        Save(config);
        return config;
    }

    public void Save(AppConfig config)
    {
        var target = string.IsNullOrWhiteSpace(config.ConfigFilePath)
            ? Path.Combine(WritableDataDirectory, "config.json")
            : config.ConfigFilePath;

        try
        {
            var dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(target, json);
        }
        catch
        {
            // Do not crash if running from a locked folder.
        }
    }

    public string ResolvePath(string configuredPath)
    {
        if (Path.IsPathRooted(configuredPath))
        {
            return Path.GetFullPath(configuredPath);
        }

        return Path.GetFullPath(Path.Combine(WritableDataDirectory, configuredPath));
    }

    private static readonly string[] DeadDefaultMirrors =
    [
        "sushi-dev55-alt/sushitools-games-repo-alt",
        "SteamAutoCracks/ManifestHub/{appId}/{appId}.lua"
    ];

    /// <summary>
    /// Removes confirmed dead or broken built-in mirror URLs from existing config files
    /// while preserving any custom mirrors added by the user.
    /// </summary>
    public static int PruneDeadDefaultMirrors(List<string> artifactZips) =>
        artifactZips.RemoveAll(url =>
            string.IsNullOrWhiteSpace(url) ||
            DeadDefaultMirrors.Any(dead => url.Contains(dead, StringComparison.OrdinalIgnoreCase)));

    private static AppConfig? TryReadConfig(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".write_test_{Guid.NewGuid():N}");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string GetStPluginDir(string steamPath) =>
        Path.Combine(NormalizePath(steamPath), "config", "stplug-in");

    public static string GetDepotCacheDir(string steamPath) =>
        Path.Combine(NormalizePath(steamPath), "depotcache");

    public static bool IsSteamToolsLoaderPresent(string steamPath)
    {
        if (string.IsNullOrWhiteSpace(steamPath) || !Directory.Exists(steamPath))
            return false;

        return File.Exists(Path.Combine(steamPath, "hid.dll"))
            || Directory.Exists(GetStPluginDir(steamPath));
    }

    public static bool IsAppInstalledInSteam(string steamPath, int appId, AppConfig? config = null)
    {
        if (config is not null)
        {
            var builtinLua = Path.Combine(ResolveWorkspacePath(config, config.DownloadDir), $"{appId}.lua");
            if (File.Exists(builtinLua))
                return true;
        }

        if (string.IsNullOrWhiteSpace(steamPath))
            return false;

        var luaInPlugin = Path.Combine(GetStPluginDir(steamPath), $"{appId}.lua");
        var luaInDepot = Path.Combine(GetDepotCacheDir(steamPath), $"{appId}.lua");
        return File.Exists(luaInPlugin) || File.Exists(luaInDepot);
    }

    public static string ResolveWorkspacePath(AppConfig config, string configuredPath)
    {
        if (Path.IsPathRooted(configuredPath))
            return Path.GetFullPath(configuredPath);

        var root = !string.IsNullOrWhiteSpace(config.ConfigFilePath)
            ? Path.GetDirectoryName(config.ConfigFilePath)
            : null;
        root = string.IsNullOrWhiteSpace(root) ? GetDefaultDocumentsWorkspace() : root;
        return Path.GetFullPath(Path.Combine(root, configuredPath));
    }

    public static string? DetectSteamPath()
    {
        if (OperatingSystem.IsWindows())
        {
            var candidates = new (RegistryHive Hive, string SubKey, string ValueName)[]
            {
                (RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                (RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamExe"),
                (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                (RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath")
            };

            foreach (var (hive, subKey, valueName) in candidates)
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
                    using var key = baseKey.OpenSubKey(subKey);
                    var raw = key?.GetValue(valueName) as string;
                    if (string.IsNullOrWhiteSpace(raw))
                        continue;

                    var normalized = NormalizePath(raw);
                    if (valueName.Equals("SteamExe", StringComparison.OrdinalIgnoreCase) &&
                        normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        normalized = Path.GetDirectoryName(normalized) ?? normalized;
                    }

                    if (Directory.Exists(normalized))
                        return normalized;
                }
                catch
                {
                    // Continue trying next registry key.
                }
            }
        }

        string[] fallbacks =
        [
            @"C:\Program Files (x86)\Steam",
            @"C:\Program Files\Steam"
        ];

        return fallbacks.FirstOrDefault(Directory.Exists);
    }

    public static string NormalizePath(string path) =>
        path.Trim().Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);
}
