using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Executes the 5-step Add-to-Steam workflow:
/// 1. Resolve Steam paths and sources
/// 2. Download artifacts
/// 3. Validate payloads
/// 4. Back up existing Steam files
/// 5. Write .lua / .manifest to SteamTools/Steam directories & register app in library
/// </summary>
public sealed class SteamInstallerService
{
    private readonly AppConfig _config;
    private readonly ArtifactService _artifacts;
    private readonly BackupService _backups;
    private readonly AppLogger _logger;
    private readonly string _cacheRoot;
    private readonly string _luaScriptsDir;

    public SteamInstallerService(
        AppConfig config,
        ArtifactService artifacts,
        BackupService backups,
        AppLogger logger,
        string cacheRoot,
        string? luaScriptsDir = null)
    {
        _config = config;
        _artifacts = artifacts;
        _backups = backups;
        _logger = logger;
        _cacheRoot = cacheRoot;
        if (!string.IsNullOrWhiteSpace(luaScriptsDir))
        {
            _luaScriptsDir = Path.GetFullPath(luaScriptsDir);
        }
        else if (!string.IsNullOrWhiteSpace(config.ConfigFilePath))
        {
            _luaScriptsDir = ConfigService.ResolveWorkspacePath(config, config.DownloadDir);
        }
        else
        {
            var baseDir = Path.GetDirectoryName(Path.GetFullPath(cacheRoot)) ?? Path.GetFullPath(cacheRoot);
            _luaScriptsDir = Path.Combine(baseDir, config.DownloadDir);
        }
    }

    public async Task<InstallResult> InstallAsync(
        GameResult game,
        IProgress<InstallStepProgress> stepProgress,
        CancellationToken ct = default,
        IProgress<string>? logProgress = null)
    {
        void EmitLog(string msg) =>
            logProgress?.Report($"[{DateTime.Now:HH:mm:ss.fff}] {msg}");

        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        var stPluginDir = ConfigService.GetStPluginDir(steamRoot);
        var depotCacheDir = ConfigService.GetDepotCacheDir(steamRoot);
        var configDepotCacheDir = Path.Combine(steamRoot, "config", "depotcache");
        var writtenFiles = new List<string>();
        var backedUpFiles = new List<string>();
        string? backupSessionDir = null;

        try
        {
            EmitLog($"Starting load pipeline for {game.Title} (AppID {game.AppId})...");
            // Step 1: Resolve Steam environment
            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 0,
                Name = "Resolve Steam directories",
                Status = StepStatus.Running,
                Detail = steamRoot
            });

            if (string.IsNullOrWhiteSpace(steamRoot))
                throw new InvalidOperationException("Steam path is not configured.");

            var useSteamToolsFallback = _config.InjectionMode == InjectionEngineMode.SteamToolsFallback;
            var primaryLuaTargetDir = useSteamToolsFallback ? stPluginDir : _luaScriptsDir;

            Directory.CreateDirectory(_luaScriptsDir);
            if (useSteamToolsFallback)
                Directory.CreateDirectory(stPluginDir);
            Directory.CreateDirectory(depotCacheDir);
            EmitLog($"Injection mode: {(_config.InjectionMode == InjectionEngineMode.SteamToolsFallback ? "SteamTools Fallback (stplug-in)" : "Built-in Primary (Documents lua-scripts + depotcache)")}");
            EmitLog($"Target Lua dir: {primaryLuaTargetDir}");
            EmitLog($"Target Manifest dir: {depotCacheDir}");

            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 0,
                Name = "Resolve Steam directories",
                Status = StepStatus.Succeeded,
                Detail = $"{primaryLuaTargetDir} | {depotCacheDir}"
            });

            // Step 2: Download matching .lua and .manifest files
            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 1,
                Name = "Download .lua and .manifest files",
                Status = StepStatus.Running,
                Detail = $"Fetching artifacts for AppID {game.AppId}..."
            });

            var detailProgress = new Progress<string>(msg =>
            {
                EmitLog(msg);
                stepProgress.Report(new InstallStepProgress
                {
                    StepIndex = 1,
                    Name = "Download .lua and .manifest files",
                    Status = StepStatus.Running,
                    Detail = msg
                });
            });

            var (bundle, downloadErr) = await _artifacts.DownloadBundleAsync(game.AppId, detailProgress, ct)
                .ConfigureAwait(false);

            if (bundle is null || bundle.Files.Count == 0)
            {
                var finalErr = downloadErr ?? $"Could not download artifacts for AppID {game.AppId}.";
                if (finalErr.StartsWith("No Lua or manifest files found", StringComparison.OrdinalIgnoreCase) &&
                    ((game.ReleaseDateUtc.HasValue && game.ReleaseDateUtc.Value > DateTimeOffset.UtcNow) ||
                     (!string.IsNullOrWhiteSpace(game.ReleaseDateText) && game.ReleaseDateText.Contains("coming soon", StringComparison.OrdinalIgnoreCase))))
                {
                    var dateLabel = !string.IsNullOrWhiteSpace(game.ReleaseDateText)
                        ? game.ReleaseDateText
                        : game.ReleaseDateUtc!.Value.ToString("d MMM yyyy");
                    finalErr = $"{game.Title} (AppID {game.AppId}) has not released yet ({dateLabel}), so Lua and manifest files are not available yet.";
                }

                EmitLog($"ERROR: {finalErr}");
                stepProgress.Report(new InstallStepProgress
                {
                    StepIndex = 1,
                    Name = "Download .lua and .manifest files",
                    Status = StepStatus.Failed,
                    Detail = finalErr
                });

                return FailResult(game, finalErr, steamRoot);
            }

            EmitLog($"Acquired {bundle.Files.Count} file(s) from {bundle.SourceSummary}");
            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 1,
                Name = "Download .lua and .manifest files",
                Status = StepStatus.Succeeded,
                Detail = $"{bundle.Files.Count} file(s) from {bundle.SourceSummary}"
            });

            // Step 3: Validate every artifact before touching Steam directories
            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 2,
                Name = "Validate downloaded payloads",
                Status = StepStatus.Running,
                Detail = "Checking size, extensions, and headers..."
            });

            foreach (var file in bundle.Files)
            {
                var check = ArtifactValidator.Validate(file.FileName, file.Content);
                EmitLog($"Validate {file.FileName} ({file.Content.Length} B): {check.Reason}");
                if (!check.IsValid)
                {
                    stepProgress.Report(new InstallStepProgress
                    {
                        StepIndex = 2,
                        Name = "Validate downloaded payloads",
                        Status = StepStatus.Failed,
                        Detail = check.Reason
                    });
                    return FailResult(game, $"Validation failed: {check.Reason}", steamRoot);
                }
            }

            if (!bundle.Files.Any(f => f.Kind == ArtifactKind.Lua))
            {
                var msg = $"Bundle for AppID {game.AppId} is missing a valid .lua file.";
                EmitLog($"ERROR: {msg}");
                stepProgress.Report(new InstallStepProgress
                {
                    StepIndex = 2,
                    Name = "Validate downloaded payloads",
                    Status = StepStatus.Failed,
                    Detail = msg
                });
                return FailResult(game, msg, steamRoot);
            }

            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 2,
                Name = "Validate downloaded payloads",
                Status = StepStatus.Succeeded,
                Detail = $"Validated {bundle.Files.Count} file(s)"
            });

            // Step 4: Back up any existing files that will be overwritten
            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 3,
                Name = "Back up existing Steam files",
                Status = StepStatus.Running,
                Detail = "Checking for existing files..."
            });

            var candidateSessionDir = _backups.CreateSessionDirectoryPath();
            var targets = MapTargets(bundle.Files, game.AppId, steamRoot, primaryLuaTargetDir, depotCacheDir);

            // Parse Lua directives cleanly for structured logging.
            foreach (var luaFile in bundle.Files.Where(f => f.Kind == ArtifactKind.Lua))
            {
                var parsedLua = LuaScriptParser.Parse(Encoding.UTF8.GetString(luaFile.Content));
                EmitLog($"Parsed {luaFile.FileName}: {parsedLua.Apps.Count} addappid entry(s), {parsedLua.Manifests.Count} manifest ref(s).");
            }

            foreach (var (file, targetPath, backupSubFolder) in targets)
            {
                var backedUp = _backups.BackupIfExists(targetPath, candidateSessionDir, backupSubFolder);
                if (backedUp is not null)
                {
                    backupSessionDir = candidateSessionDir;
                    backedUpFiles.Add(backedUp);
                    EmitLog($"Backed up {targetPath} -> {backedUp}");
                }
            }

            if (backedUpFiles.Count == 0)
                EmitLog("Backup step skipped (no existing target files overwritten).");

            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 3,
                Name = "Back up existing Steam files",
                Status = backedUpFiles.Count > 0 ? StepStatus.Succeeded : StepStatus.Skipped,
                Detail = backedUpFiles.Count > 0
                    ? $"Backed up {backedUpFiles.Count} file(s) to {backupSessionDir}"
                    : "No existing files overwritten"
            });

            // Step 5: Write files & register app in Steam library
            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 4,
                Name = "Write files & register in Steam",
                Status = StepStatus.Running,
                Detail = "Writing Lua and manifests to Steam directories..."
            });

            var mirrorConfigDepot = Directory.Exists(configDepotCacheDir);

            foreach (var (file, targetPath, _) in targets)
            {
                ct.ThrowIfCancellationRequested();
                var parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);

                var bytesToWrite = file.Kind == ArtifactKind.Lua
                    ? EnsureAppIdRegisteredInLua(file.Content, game.AppId)
                    : file.Content;

                File.WriteAllBytes(targetPath, bytesToWrite);
                _logger.FileWrite(targetPath, bytesToWrite.Length,
                    backedUpFiles.FirstOrDefault(b => Path.GetFileName(b).Equals(Path.GetFileName(targetPath), StringComparison.OrdinalIgnoreCase)));
                writtenFiles.Add(targetPath);
                EmitLog($"Wrote {targetPath} ({bytesToWrite.Length:N0} bytes)");

                if (file.Kind == ArtifactKind.Manifest && mirrorConfigDepot)
                {
                    var mirrorPath = Path.Combine(configDepotCacheDir, file.FileName);
                    File.WriteAllBytes(mirrorPath, bytesToWrite);
                    writtenFiles.Add(mirrorPath);
                    EmitLog($"Mirrored manifest -> {mirrorPath}");
                }
            }

            RecordInstalledIndex(game, bundle.SourceSummary, writtenFiles);
            EmitLog($"Completed Steam registration for AppID {game.AppId}.");

            var steamRunning = IsSteamProcessRunning();
            var loaderPresent = ConfigService.IsSteamToolsLoaderPresent(steamRoot);

            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 4,
                Name = "Write files & register in Steam",
                Status = StepStatus.Succeeded,
                Detail = $"Registered AppID {game.AppId} ({writtenFiles.Count} files written)"
            });

            var summary = steamRunning
                ? $"Installed {game.Title} ({game.AppId}). Restart Steam for SteamTools to reload stplug-in."
                : $"Installed {game.Title} ({game.AppId}). Launch Steam to see it in your library.";

            _logger.Info("INSTALL", $"SUCCESS AppID={game.AppId} files={writtenFiles.Count} backups={backedUpFiles.Count}");

            return new InstallResult
            {
                Succeeded = true,
                AppId = game.AppId,
                Title = game.Title,
                Summary = summary,
                SourceUsed = bundle.SourceSummary,
                BackupDirectory = backupSessionDir,
                WrittenFiles = writtenFiles,
                BackedUpFiles = backedUpFiles,
                CachedFiles = bundle.Files.Select(f => f.CachedDownloadPath).Where(p => !string.IsNullOrEmpty(p)).ToList(),
                LogFilePath = _logger.CurrentLogFilePath,
                SteamRunning = steamRunning,
                SteamToolsLoaderDetected = loaderPresent
            };
        }
        catch (OperationCanceledException)
        {
            EmitLog("Cancelled by user.");
            _logger.Warn("INSTALL", $"Cancelled AppID={game.AppId}");
            return FailResult(game, "Installation cancelled.", steamRoot);
        }
        catch (UnauthorizedAccessException ex)
        {
            var msg = $"Permission denied writing to Steam directory ({ex.Message}). Run as Administrator or check folder permissions.";
            EmitLog($"ERROR: {msg}");
            _logger.Error("INSTALL", msg);
            return FailResult(game, msg, steamRoot);
        }
        catch (IOException ex)
        {
            var msg = $"File I/O error ({ex.Message}). If Steam is locking a file, close Steam and retry.";
            EmitLog($"ERROR: {msg}");
            _logger.Error("INSTALL", msg);
            return FailResult(game, msg, steamRoot);
        }
        catch (Exception ex)
        {
            EmitLog($"ERROR: {ex.Message}");
            _logger.Error("INSTALL", $"Failed AppID={game.AppId}: {ex.Message}");
            return FailResult(game, ex.Message, steamRoot);
        }
    }

    /// <summary>
    /// Unloads an app from SteamTools by backing up and removing its .lua from config/stplug-in
    /// and any unshared .manifest files referenced by setManifestid(...) from depotcache.
    /// </summary>
    public async Task<InstallResult> UnloadAsync(
        GameResult game,
        IProgress<InstallStepProgress> stepProgress,
        CancellationToken ct = default,
        IProgress<string>? logProgress = null)
    {
        void EmitLog(string msg) =>
            logProgress?.Report($"[{DateTime.Now:HH:mm:ss.fff}] {msg}");

        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        var stPluginDir = ConfigService.GetStPluginDir(steamRoot);
        var depotCacheDir = ConfigService.GetDepotCacheDir(steamRoot);
        var configDepotCacheDir = Path.Combine(steamRoot, "config", "depotcache");
        var luaPluginPath = Path.Combine(stPluginDir, $"{game.AppId}.lua");
        var luaBuiltinPath = Path.Combine(_luaScriptsDir, $"{game.AppId}.lua");
        var activeLuaPaths = new[] { luaPluginPath, luaBuiltinPath }
            .Where(File.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var backedUpFiles = new List<string>();
        var removedFiles = new List<string>();
        string? backupSessionDir = null;

        try
        {
            EmitLog($"Starting unload for {game.Title} (AppID {game.AppId})...");
            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 0,
                Name = "Locate staged scripts",
                Status = StepStatus.Running,
                Detail = activeLuaPaths.FirstOrDefault() ?? luaBuiltinPath
            });

            if (activeLuaPaths.Count == 0)
            {
                EmitLog($"Not found in {stPluginDir} or {_luaScriptsDir}");
                stepProgress.Report(new InstallStepProgress
                {
                    StepIndex = 0,
                    Name = "Locate staged scripts",
                    Status = StepStatus.Failed,
                    Detail = $"Not found: AppID {game.AppId}.lua"
                });
                return FailResult(game, $"AppID {game.AppId} is not currently loaded.", steamRoot);
            }

            var candidateManifests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var lp in activeLuaPaths)
            {
                var luaText = await File.ReadAllTextAsync(lp, ct).ConfigureAwait(false);
                foreach (var mf in ParseManifestFilenames(luaText))
                    candidateManifests.Add(mf);
            }
            EmitLog($"Found {activeLuaPaths.Count} staged Lua file(s) referencing {candidateManifests.Count} manifest(s).");

            // Preserve manifests still referenced by any other loaded .lua file in either stplug-in or built-in lua-scripts.
            var sharedManifests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var activeFullPaths = activeLuaPaths.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var luaDir in new[] { stPluginDir, _luaScriptsDir }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(luaDir)) continue;
                foreach (var otherLua in Directory.GetFiles(luaDir, "*.lua"))
                {
                    if (activeFullPaths.Contains(Path.GetFullPath(otherLua)))
                        continue;

                    var otherText = File.ReadAllText(otherLua);
                    foreach (var m in ParseManifestFilenames(otherText))
                        sharedManifests.Add(m);
                }
            }

            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 0,
                Name = "Locate staged scripts",
                Status = StepStatus.Succeeded,
                Detail = $"Found {activeLuaPaths.Count} Lua script(s) ({candidateManifests.Count} manifest ref(s))"
            });

            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 1,
                Name = "Back up before unloading",
                Status = StepStatus.Running,
                Detail = "Archiving existing files to backups/..."
            });

            var sessionDir = _backups.CreateSessionDirectoryPath();
            foreach (var lp in activeLuaPaths)
            {
                var luaBackup = _backups.BackupIfExists(lp, sessionDir, "lua-scripts");
                if (luaBackup is not null)
                {
                    backupSessionDir = sessionDir;
                    backedUpFiles.Add(luaBackup);
                    EmitLog($"Backed up {lp} -> {luaBackup}");
                }
            }

            var manifestsToDelete = new List<string>();
            foreach (var mf in candidateManifests)
            {
                if (sharedManifests.Contains(mf))
                {
                    EmitLog($"Preserved shared manifest {mf}");
                    continue;
                }

                foreach (var dir in new[] { depotCacheDir, configDepotCacheDir })
                {
                    var mfPath = Path.Combine(dir, mf);
                    if (!File.Exists(mfPath)) continue;

                    var mfBackup = _backups.BackupIfExists(mfPath, sessionDir, "depotcache");
                    if (mfBackup is not null)
                    {
                        backupSessionDir = sessionDir;
                        backedUpFiles.Add(mfBackup);
                        EmitLog($"Backed up {mfPath} -> {mfBackup}");
                    }
                    manifestsToDelete.Add(mfPath);
                }
            }

            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 1,
                Name = "Back up before unloading",
                Status = StepStatus.Succeeded,
                Detail = $"Backed up {backedUpFiles.Count} file(s)"
            });

            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 2,
                Name = "Unload from Steam directories",
                Status = StepStatus.Running,
                Detail = "Removing .lua and unshared manifests..."
            });

            foreach (var lp in activeLuaPaths)
            {
                File.Delete(lp);
                removedFiles.Add(lp);
                EmitLog($"Removed {lp}");
                _logger.Info("UNLOAD", $"Removed {lp}");
            }

            foreach (var mfPath in manifestsToDelete)
            {
                ct.ThrowIfCancellationRequested();
                File.Delete(mfPath);
                removedFiles.Add(mfPath);
                EmitLog($"Removed {mfPath}");
                _logger.Info("UNLOAD", $"Removed unshared manifest {mfPath}");
            }

            RemoveFromInstalledIndex(game.AppId);
            EmitLog($"Unload completed for AppID {game.AppId}.");

            stepProgress.Report(new InstallStepProgress
            {
                StepIndex = 2,
                Name = "Unload from Steam directories",
                Status = StepStatus.Succeeded,
                Detail = $"Unloaded {removedFiles.Count} file(s)"
            });

            var steamRunning = IsSteamProcessRunning();
            return new InstallResult
            {
                Succeeded = true,
                AppId = game.AppId,
                Title = game.Title,
                Summary = steamRunning
                    ? $"Unloaded {game.Title} ({game.AppId}). Restart Steam to refresh your library."
                    : $"Unloaded {game.Title} ({game.AppId}).",
                SourceUsed = "Unload",
                BackupDirectory = backupSessionDir,
                WrittenFiles = removedFiles,
                BackedUpFiles = backedUpFiles,
                LogFilePath = _logger.CurrentLogFilePath,
                SteamRunning = steamRunning,
                SteamToolsLoaderDetected = ConfigService.IsSteamToolsLoaderPresent(steamRoot)
            };
        }
        catch (Exception ex)
        {
            EmitLog($"ERROR: {ex.Message}");
            _logger.Error("UNLOAD", $"Failed unloading AppID={game.AppId}: {ex.Message}");
            return FailResult(game, ex.Message, steamRoot);
        }
    }

    private static List<string> ParseManifestFilenames(string luaText) =>
        LuaScriptParser.Parse(luaText)
            .Manifests
            .Select(m => $"{m.DepotId}_{m.ManifestId}.manifest")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private void RemoveFromInstalledIndex(int appId)
    {
        try
        {
            var indexPath = Path.Combine(_cacheRoot, "installed.json");
            if (!File.Exists(indexPath)) return;
            var records = JsonSerializer.Deserialize<Dictionary<int, InstalledRecord>>(File.ReadAllText(indexPath)) ?? [];
            if (records.Remove(appId))
            {
                File.WriteAllText(indexPath, JsonSerializer.Serialize(records, new JsonSerializerOptions { WriteIndented = true }));
            }
        }
        catch
        {
            // Non-critical index cleanup.
        }
    }

    private static List<(ArtifactFile File, string TargetPath, string BackupSubFolder)> MapTargets(
        List<ArtifactFile> files,
        int appId,
        string steamRoot,
        string stPluginDir,
        string depotCacheDir)
    {
        var targets = new List<(ArtifactFile, string, string)>();
        foreach (var file in files)
        {
            switch (file.Kind)
            {
                case ArtifactKind.Lua:
                {
                    var luaName = file.FileName.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)
                        ? file.FileName
                        : $"{appId}.lua";
                    targets.Add((file, Path.Combine(stPluginDir, luaName), "stplug-in"));
                    break;
                }
                case ArtifactKind.Manifest:
                    targets.Add((file, Path.Combine(depotCacheDir, file.FileName), "depotcache"));
                    break;
                case ArtifactKind.Acf:
                    targets.Add((file, Path.Combine(steamRoot, "steamapps", file.FileName), "steamapps"));
                    break;
                case ArtifactKind.KeyVdf:
                    // Key.vdf is cached/downloaded for reference; SteamTools uses the .lua addappid() keys.
                    break;
            }
        }
        return targets;
    }

    /// <summary>
    /// Ensures the Lua registration script explicitly calls addappid(appId) so SteamTools registers the app.
    /// </summary>
    public static byte[] EnsureAppIdRegisteredInLua(byte[] luaBytes, int appId)
    {
        var text = Encoding.UTF8.GetString(luaBytes);
        var directive = $"addappid({appId})";
        if (text.Contains(directive, StringComparison.OrdinalIgnoreCase) ||
            text.Contains($"addappid({appId},", StringComparison.OrdinalIgnoreCase))
        {
            return luaBytes;
        }

        var updated = $"{directive}{Environment.NewLine}{text}";
        return Encoding.UTF8.GetBytes(updated);
    }

    private void RecordInstalledIndex(GameResult game, string source, List<string> writtenFiles)
    {
        try
        {
            Directory.CreateDirectory(_cacheRoot);
            var indexPath = Path.Combine(_cacheRoot, "installed.json");
            Dictionary<int, InstalledRecord> records = [];
            if (File.Exists(indexPath))
            {
                records = JsonSerializer.Deserialize<Dictionary<int, InstalledRecord>>(File.ReadAllText(indexPath)) ?? [];
            }

            records[game.AppId] = new InstalledRecord
            {
                AppId = game.AppId,
                Title = game.Title,
                Source = source,
                InstalledAtUtc = DateTimeOffset.UtcNow,
                Files = writtenFiles
            };

            File.WriteAllText(indexPath, JsonSerializer.Serialize(records, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Non-critical index update.
        }
    }

    private InstallResult FailResult(GameResult game, string error, string steamRoot) => new()
    {
        Succeeded = false,
        AppId = game.AppId,
        Title = game.Title,
        Summary = "Installation failed.",
        ErrorMessage = error,
        LogFilePath = _logger.CurrentLogFilePath,
        SteamRunning = IsSteamProcessRunning(),
        SteamToolsLoaderDetected = ConfigService.IsSteamToolsLoaderPresent(steamRoot)
    };

    private static bool IsSteamProcessRunning()
    {
        try
        {
            return Process.GetProcessesByName("steam").Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private sealed class InstalledRecord
    {
        public int AppId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Source { get; set; } = string.Empty;
        public DateTimeOffset InstalledAtUtc { get; set; }
        public List<string> Files { get; set; } = [];
    }
}
