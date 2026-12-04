using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using STLoader.Models;

namespace STLoader.Services;

public sealed record CloudSyncReport(
    bool Succeeded,
    string Summary,
    string? ArchivePath,
    List<string> IncludedFiles,
    List<string> RestoredFiles,
    string? ErrorMessage = null);

/// <summary>
/// Optional cloud backup and restore for Steam game saves (userdata) and achievements (appcache/stats).
/// Supports auto-detected local cloud sync folders (OneDrive, Google Drive, Dropbox, iCloud),
/// custom folders, and optional rclone remotes without storing personal credentials.
/// </summary>
public sealed class CloudSaveService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly AppConfig _config;
    private readonly BackupService _backups;
    private readonly AppLogger _logger;

    public CloudSaveService(AppConfig config, BackupService backups, AppLogger logger)
    {
        _config = config;
        _backups = backups;
        _logger = logger;
    }

    /// <summary>
    /// Discovers local cloud-synced folders installed on the user's machine.
    /// </summary>
    public static List<(string Provider, string FolderPath)> DetectLocalCloudFolders()
    {
        var found = new List<(string, string)>();

        TryAdd("OneDrive", Environment.GetEnvironmentVariable("OneDrive"));
        TryAdd("OneDriveCommercial", Environment.GetEnvironmentVariable("OneDriveCommercial"));

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            TryAdd("OneDrive", Path.Combine(userProfile, "OneDrive"));
            TryAdd("GoogleDrive", Path.Combine(userProfile, "Google Drive"));
            TryAdd("GoogleDrive", Path.Combine(userProfile, "My Drive"));
            TryAdd("Dropbox", Path.Combine(userProfile, "Dropbox"));
            TryAdd("iCloudDrive", Path.Combine(userProfile, "iCloudDrive"));
        }

        // Google Drive Desktop often mounts as a virtual drive letter containing "My Drive".
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady) continue;
                var myDrive = Path.Combine(drive.RootDirectory.FullName, "My Drive");
                TryAdd("GoogleDrive", myDrive);
            }
            catch
            {
                // Ignore inaccessible drives.
            }
        }

        return found
            .DistinctBy(x => x.Item2, StringComparer.OrdinalIgnoreCase)
            .ToList();

        void TryAdd(string provider, string? path)
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                found.Add((provider, Path.GetFullPath(path)));
        }
    }

    public string? ResolveEffectiveBackupRoot()
    {
        if (!string.IsNullOrWhiteSpace(_config.CloudBackup.SyncFolder))
        {
            var full = Path.GetFullPath(_config.CloudBackup.SyncFolder);
            var folderName = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (folderName.Equals("cloud-saves", StringComparison.OrdinalIgnoreCase) ||
                folderName.Equals("STLoader-CloudBackups", StringComparison.OrdinalIgnoreCase))
            {
                return full;
            }
            return Path.Combine(full, "STLoader-CloudBackups");
        }

        var detected = DetectLocalCloudFolders();
        if (detected.Count > 0)
        {
            if (!string.Equals(_config.CloudBackup.Provider, "Auto", StringComparison.OrdinalIgnoreCase))
            {
                var match = detected.FirstOrDefault(d =>
                    d.Provider.Contains(_config.CloudBackup.Provider, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(match.FolderPath))
                    return Path.Combine(match.FolderPath, "STLoader-CloudBackups");
            }

            return Path.Combine(detected[0].FolderPath, "STLoader-CloudBackups");
        }

        return Path.Combine(ConfigService.GetDefaultDocumentsWorkspace(), "cloud-saves");
    }

    public string ResolveAchievementsBackupRoot()
    {
        if (!string.IsNullOrWhiteSpace(_config.ConfigFilePath))
        {
            var workspace = Path.GetDirectoryName(_config.ConfigFilePath);
            if (!string.IsNullOrWhiteSpace(workspace))
                return Path.Combine(workspace, "achievements");
        }

        return Path.Combine(ConfigService.GetDefaultDocumentsWorkspace(), "achievements");
    }

    public async Task<CloudSyncReport> BackupAppAsync(int appId, string? title = null, CancellationToken ct = default)
    {
        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
        {
            return new CloudSyncReport(false, "Steam directory not found.", null, [], [],
                "Configure a valid Steam installation path first.");
        }

        var backupRoot = ResolveEffectiveBackupRoot();
        var useRclone = !string.IsNullOrWhiteSpace(_config.CloudBackup.RcloneRemote);

        if (string.IsNullOrWhiteSpace(backupRoot) && !useRclone)
        {
            return new CloudSyncReport(false, "No cloud sync folder configured.", null, [], [],
                "Select a Google Drive / OneDrive / custom sync folder or configure an rclone remote.");
        }

        var filesToArchive = CollectSteamSaveAndAchievementFiles(steamRoot, appId);
        if (filesToArchive.Count == 0)
        {
            return new CloudSyncReport(false, $"No local saves or achievement stats found for AppID {appId}.",
                null, [], [],
                $"Checked {Path.Combine(steamRoot, "userdata")} and {Path.Combine(steamRoot, "appcache", "stats")}.");
        }

        var stagingDir = backupRoot ?? Path.Combine(Path.GetTempPath(), "STLoader_CloudStage");
        var appBackupDir = Path.Combine(stagingDir, appId.ToString());
        Directory.CreateDirectory(appBackupDir);

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var zipPath = Path.Combine(appBackupDir, $"save-ach-{appId}-{stamp}.zip");
        var includedRelative = new List<string>();

        await Task.Run(() =>
        {
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                foreach (var (fullPath, relPath) in filesToArchive)
                {
                    ct.ThrowIfCancellationRequested();
                    zip.CreateEntryFromFile(fullPath, relPath.Replace('\\', '/'), CompressionLevel.Optimal);
                    includedRelative.Add(relPath);
                }

                var metaEntry = zip.CreateEntry("snapshot-meta.json");
                using var sw = new StreamWriter(metaEntry.Open());
                sw.Write(JsonSerializer.Serialize(new
                {
                    AppId = appId,
                    Title = title ?? $"AppID {appId}",
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    Files = includedRelative
                }, JsonOptions));
            }
        }, ct).ConfigureAwait(false);

        _logger.Info("CLOUDSYNC", $"Created backup archive {zipPath} ({includedRelative.Count} file(s))");

        // Mirror achievement stat binaries to Documents\STLoader\achievements\<appId>\ for easy direct inspection.
        try
        {
            var achFiles = filesToArchive.Where(f => f.RelativePath.StartsWith("appcache", StringComparison.OrdinalIgnoreCase)).ToList();
            if (achFiles.Count > 0)
            {
                var achAppDir = Path.Combine(ResolveAchievementsBackupRoot(), appId.ToString());
                Directory.CreateDirectory(achAppDir);
                foreach (var (fullPath, _) in achFiles)
                    File.Copy(fullPath, Path.Combine(achAppDir, Path.GetFileName(fullPath)), overwrite: true);
            }
        }
        catch
        {
            // Non-fatal achievement mirror failure.
        }

        if (useRclone)
        {
            var rcloneDest = $"{_config.CloudBackup.RcloneRemote.TrimEnd('/')}/{appId}";
            var (ok, err) = await RunRcloneAsync($"copy \"{zipPath}\" \"{rcloneDest}\"", ct).ConfigureAwait(false);
            if (!ok)
            {
                return new CloudSyncReport(false, "Local snapshot created, but rclone upload failed.", zipPath,
                    includedRelative, [], err);
            }
        }

        return new CloudSyncReport(
            true,
            $"Backed up {includedRelative.Count} save/achievement file(s) for AppID {appId}.",
            zipPath,
            includedRelative,
            []);
    }

    public async Task<CloudSyncReport> RestoreAppAsync(int appId, CancellationToken ct = default)
    {
        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
        {
            return new CloudSyncReport(false, "Steam directory not found.", null, [], [],
                "Configure a valid Steam installation path first.");
        }

        var backupRoot = ResolveEffectiveBackupRoot();
        var useRclone = !string.IsNullOrWhiteSpace(_config.CloudBackup.RcloneRemote);

        if (useRclone && !string.IsNullOrWhiteSpace(backupRoot))
        {
            var rcloneSrc = $"{_config.CloudBackup.RcloneRemote.TrimEnd('/')}/{appId}";
            var localAppDir = Path.Combine(backupRoot, appId.ToString());
            Directory.CreateDirectory(localAppDir);
            await RunRcloneAsync($"copy \"{rcloneSrc}\" \"{localAppDir}\"", ct).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(backupRoot))
        {
            return new CloudSyncReport(false, "No cloud sync folder configured.", null, [], [],
                "Select a Google Drive / OneDrive / custom sync folder first.");
        }

        var appDir = Path.Combine(backupRoot, appId.ToString());
        if (!Directory.Exists(appDir))
        {
            return new CloudSyncReport(false, $"No cloud backups found for AppID {appId}.", null, [], [],
                $"Directory not found: {appDir}");
        }

        var latestZip = Directory.GetFiles(appDir, "save-ach-*.zip")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();

        if (latestZip is null)
        {
            return new CloudSyncReport(false, $"No backup snapshots found for AppID {appId}.", null, [], [],
                $"No save-ach-*.zip files in {appDir}");
        }

        var restored = new List<string>();
        var backupSession = _backups.CreateSessionDirectoryPath();

        await Task.Run(() =>
        {
            using var zip = ZipFile.OpenRead(latestZip);
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name) ||
                    entry.FullName.Equals("snapshot-meta.json", StringComparison.OrdinalIgnoreCase))
                    continue;

                var safeRel = entry.FullName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                if (safeRel.Contains("..", StringComparison.Ordinal))
                    continue;

                var destPath = Path.GetFullPath(Path.Combine(steamRoot, safeRel));
                if (!destPath.StartsWith(Path.GetFullPath(steamRoot), StringComparison.OrdinalIgnoreCase))
                    continue;

                _backups.BackupIfExists(destPath, backupSession, "cloud-restore-pre");
                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                entry.ExtractToFile(destPath, overwrite: true);
                _logger.FileWrite(destPath, entry.Length);
                restored.Add(destPath);
            }
        }, ct).ConfigureAwait(false);

        return new CloudSyncReport(
            true,
            $"Restored {restored.Count} save/achievement file(s) from {Path.GetFileName(latestZip)}.",
            latestZip,
            [],
            restored);
    }

    public List<(string FullPath, string RelativePath)> CollectSteamSaveAndAchievementFiles(string steamRoot, int appId)
    {
        var results = new List<(string, string)>();
        var appIdStr = appId.ToString();

        var hasRule = _config.CloudBackup.PerAppRules.TryGetValue(appId, out var rule);
        var includeSaves = hasRule ? rule!.SyncSaves : _config.CloudBackup.IncludeSaves;
        var includeAchievements = hasRule ? rule!.SyncAchievements : _config.CloudBackup.IncludeAchievements;
        var includeFiles = hasRule ? rule!.SyncFiles : _config.CloudBackup.IncludeLuaScript;

        // 1. Save data: <SteamPath>\userdata\<steam3Id>\<appId>\**
        if (includeSaves)
        {
            var userdataRoot = Path.Combine(steamRoot, "userdata");
            if (Directory.Exists(userdataRoot))
            {
                foreach (var userDir in Directory.GetDirectories(userdataRoot))
                {
                    var appSaveDir = Path.Combine(userDir, appIdStr);
                    if (!Directory.Exists(appSaveDir)) continue;

                    foreach (var file in Directory.GetFiles(appSaveDir, "*", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(steamRoot, file);
                        results.Add((file, rel));
                    }
                }
            }
        }

        // 2. Achievements & stats: <SteamPath>\appcache\stats\*_<appId>.bin
        if (includeAchievements)
        {
            var statsDir = Path.Combine(steamRoot, "appcache", "stats");
            if (Directory.Exists(statsDir))
            {
                foreach (var file in Directory.GetFiles(statsDir, $"*_{appIdStr}.bin"))
                {
                    var rel = Path.GetRelativePath(steamRoot, file);
                    results.Add((file, rel));
                }
            }
        }

        // 3. Optional SteamTools lua registration script
        if (includeFiles)
        {
            var luaPath = Path.Combine(ConfigService.GetStPluginDir(steamRoot), $"{appIdStr}.lua");
            if (File.Exists(luaPath))
            {
                results.Add((luaPath, Path.GetRelativePath(steamRoot, luaPath)));
            }
        }

        return results;
    }

    private async Task<(bool Ok, string? Error)> RunRcloneAsync(string args, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo("rclone", args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, "Failed to launch rclone.");

            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            if (proc.ExitCode == 0)
                return (true, null);

            var err = await proc.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
            return (false, string.IsNullOrWhiteSpace(err) ? $"rclone exited with code {proc.ExitCode}" : err.Trim());
        }
        catch (Exception ex)
        {
            return (false, $"rclone not found or failed ({ex.Message}).");
        }
    }
}
