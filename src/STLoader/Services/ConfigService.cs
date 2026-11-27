using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Loads/saves config.json, auto-detects Steam installation from the Windows Registry,
/// and resolves workspace/SteamTools directories.
/// </summary>
public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string BaseDirectory { get; }

    public ConfigService(string? baseDirectory = null)
    {
        BaseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(baseDirectory);
    }

    public AppConfig LoadOrCreate()
    {
        var configPath = Path.Combine(BaseDirectory, "config.json");
        var defaultCopyPath = Path.Combine(BaseDirectory, "config.default.json");

        AppConfig? config = null;

        if (File.Exists(configPath))
        {
            try
            {
                var json = File.ReadAllText(configPath);
                config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            }
            catch
            {
                config = null;
            }
        }
        else if (File.Exists(defaultCopyPath))
        {
            try
            {
                var json = File.ReadAllText(defaultCopyPath);
                config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            }
            catch
            {
                config = null;
            }
        }

        config ??= new AppConfig();
        config.SourceUrls ??= new SourceUrlConfig();
        config.ConfigFilePath = configPath;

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
            ? Path.Combine(BaseDirectory, "config.json")
            : config.ConfigFilePath;

        try
        {
            var json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(target, json);
        }
        catch
        {
            // Do not crash if running from a read-only folder.
        }
    }

    public string ResolvePath(string configuredPath)
    {
        if (Path.IsPathRooted(configuredPath))
        {
            return Path.GetFullPath(configuredPath);
        }

        return Path.GetFullPath(Path.Combine(BaseDirectory, configuredPath));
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

    public static bool IsAppInstalledInSteam(string steamPath, int appId)
    {
        if (string.IsNullOrWhiteSpace(steamPath))
            return false;

        var luaInPlugin = Path.Combine(GetStPluginDir(steamPath), $"{appId}.lua");
        var luaInDepot = Path.Combine(GetDepotCacheDir(steamPath), $"{appId}.lua");
        return File.Exists(luaInPlugin) || File.Exists(luaInDepot);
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
