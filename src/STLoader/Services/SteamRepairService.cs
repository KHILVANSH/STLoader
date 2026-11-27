using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using STLoader.Models;

namespace STLoader.Services;

public sealed record DiagnosticCheck(string Name, bool Healthy, string Detail);

public sealed record RepairActionResult(
    bool Succeeded,
    string Summary,
    List<string> Details);

/// <summary>
/// Diagnoses and repairs common Steam and SteamTools issues:
/// - Misplaced .lua files in depotcache
/// - Missing addappid() directives or corrupt .lua / .manifest files
/// - Missing manifest blobs referenced by setManifestid(...)
/// - Stale/corrupt Steam appinfo/packageinfo/httpcache/htmlcache
/// - Stuck Steam processes & clean Steam restart / flushconfig
/// - Game Error 54 (SteamStub DRM unpack via Steamless)
/// - SteamTools loader (hid.dll) & Windows Defender folder exclusion
/// </summary>
public sealed partial class SteamRepairService
{
    private static readonly string[] SkipExePatterns =
    [
        "redist", "vcredist", "directx", "dxsetup", "vc_redist", "dotnet",
        "setup", "install", "uninstall", "crashreport", "crashhandler",
        "bugsplat", "easyanticheat", "battleye", "be_service", "cefprocess",
        "cef_process", "steamwebhelper", "uplay", "bootstrap"
    ];

    private readonly AppConfig _config;
    private readonly ResilientHttpClient _http;
    private readonly BackupService _backups;
    private readonly AppLogger _logger;
    private readonly string _downloadRoot;

    [GeneratedRegex(@"setManifestid\s*\(\s*(\d+)\s*,\s*[""'](\d+)[""']\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex SetManifestIdRegex();

    [GeneratedRegex(@"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPathRegex();

    [GeneratedRegex(@"""installdir""\s+""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex AcfInstallDirRegex();

    public SteamRepairService(
        AppConfig config,
        ResilientHttpClient http,
        BackupService backups,
        AppLogger logger,
        string downloadRoot)
    {
        _config = config;
        _http = http;
        _backups = backups;
        _logger = logger;
        _downloadRoot = downloadRoot;
    }

    public List<DiagnosticCheck> Diagnose()
    {
        var checks = new List<DiagnosticCheck>();
        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);

        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
        {
            checks.Add(new DiagnosticCheck("Steam Installation", false, $"Steam directory not found at '{steamRoot}'."));
            return checks;
        }

        var steamExe = Path.Combine(steamRoot, "steam.exe");
        checks.Add(new DiagnosticCheck("Steam Installation", File.Exists(steamExe),
            File.Exists(steamExe) ? $"Found {steamExe}" : $"steam.exe missing in {steamRoot}"));

        var hidDll = Path.Combine(steamRoot, "hid.dll");
        checks.Add(new DiagnosticCheck("SteamTools Loader (hid.dll)", File.Exists(hidDll),
            File.Exists(hidDll) ? $"Present ({new FileInfo(hidDll).Length:N0} bytes)" : "hid.dll missing from Steam root"));

        var stPluginDir = ConfigService.GetStPluginDir(steamRoot);
        var depotCacheDir = ConfigService.GetDepotCacheDir(steamRoot);
        checks.Add(new DiagnosticCheck("SteamTools Folders",
            Directory.Exists(stPluginDir) && Directory.Exists(depotCacheDir),
            $"stplug-in: {Directory.Exists(stPluginDir)} | depotcache: {Directory.Exists(depotCacheDir)}"));

        // Misplaced .lua files in depotcache
        var misplacedLua = Directory.Exists(depotCacheDir)
            ? Directory.GetFiles(depotCacheDir, "*.lua").Select(Path.GetFileName).ToList()
            : [];
        checks.Add(new DiagnosticCheck("Misplaced Lua Files", misplacedLua.Count == 0,
            misplacedLua.Count == 0
                ? "No .lua files misplaced in depotcache"
                : $"{misplacedLua.Count} .lua file(s) sitting in depotcache ({string.Join(", ", misplacedLua.Take(4))})"));

        // Validate loaded .lua scripts & missing manifest refs
        var corruptLuas = new List<string>();
        var missingAddAppId = new List<string>();
        var missingGameManifests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missingRedistManifests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var configDepotDir = Path.Combine(steamRoot, "config", "depotcache");

        if (Directory.Exists(stPluginDir))
        {
            foreach (var luaFile in Directory.GetFiles(stPluginDir, "*.lua"))
            {
                var name = Path.GetFileName(luaFile);
                var bytes = File.ReadAllBytes(luaFile);
                if (!ArtifactValidator.Validate(name, bytes).IsValid)
                {
                    corruptLuas.Add(name);
                    continue;
                }

                var text = Encoding.UTF8.GetString(bytes);
                if (int.TryParse(Path.GetFileNameWithoutExtension(luaFile), out var appId) &&
                    !text.Contains($"addappid({appId})", StringComparison.OrdinalIgnoreCase) &&
                    !text.Contains($"addappid({appId},", StringComparison.OrdinalIgnoreCase))
                {
                    missingAddAppId.Add(name);
                }

                foreach (Match m in SetManifestIdRegex().Matches(text))
                {
                    var depotStr = m.Groups[1].Value;
                    var mf = $"{depotStr}_{m.Groups[2].Value}.manifest";
                    var inDepot = File.Exists(Path.Combine(depotCacheDir, mf));
                    var inConfigDepot = File.Exists(Path.Combine(configDepotDir, mf));
                    if (!inDepot && !inConfigDepot)
                    {
                        if (IsSharedRedistDepot(depotStr))
                            missingRedistManifests.Add(mf);
                        else
                            missingGameManifests.Add(mf);
                    }
                }
            }
        }

        checks.Add(new DiagnosticCheck("Lua Script Integrity",
            corruptLuas.Count == 0 && missingAddAppId.Count == 0,
            corruptLuas.Count == 0 && missingAddAppId.Count == 0
                ? "All stplug-in .lua scripts look valid"
                : $"Corrupt: {corruptLuas.Count}, Missing addappid(): {missingAddAppId.Count}"));

        var manifestSummary = (missingGameManifests.Count, missingRedistManifests.Count) switch
        {
            (0, 0) => "All referenced .manifest files exist in depotcache",
            (0, > 0) => $"All game manifests present ({missingRedistManifests.Count} shared Steamworks redist ref(s) handled by Steam)",
            _ => $"{missingGameManifests.Count} game manifest(s) missing ({string.Join(", ", missingGameManifests.Take(4))})"
        };

        checks.Add(new DiagnosticCheck("Manifest References",
            missingGameManifests.Count == 0,
            manifestSummary));

        // Corrupt manifests in depotcache
        var corruptManifests = new List<string>();
        if (Directory.Exists(depotCacheDir))
        {
            foreach (var mfFile in Directory.GetFiles(depotCacheDir, "*.manifest"))
            {
                var name = Path.GetFileName(mfFile);
                var len = new FileInfo(mfFile).Length;
                if (len < 16)
                {
                    corruptManifests.Add(name);
                    continue;
                }

                var head = new byte[Math.Min(64, (int)len)];
                using (var fs = File.OpenRead(mfFile))
                {
                    _ = fs.Read(head, 0, head.Length);
                }
                if (!ArtifactValidator.Validate(name, head).IsValid)
                    corruptManifests.Add(name);
            }
        }

        checks.Add(new DiagnosticCheck("Depot Manifest Headers",
            corruptManifests.Count == 0,
            corruptManifests.Count == 0
                ? "All depotcache .manifest headers valid"
                : $"{corruptManifests.Count} invalid/corrupt manifest(s) found"));

        // Check steam.cfg for conflicting bootstrapper rules
        var steamCfg = Path.Combine(steamRoot, "steam.cfg");
        var cfgHasIssue = File.Exists(steamCfg) &&
                          File.ReadAllText(steamCfg).Contains("BootStrapperInhibitAll", StringComparison.OrdinalIgnoreCase);
        checks.Add(new DiagnosticCheck("steam.cfg Configuration", !cfgHasIssue,
            cfgHasIssue
                ? "steam.cfg contains BootStrapperInhibitAll (may block updates/bootstrap)"
                : File.Exists(steamCfg) ? "steam.cfg present without inhibit flags" : "No conflicting steam.cfg"));

        var steamRunning = Process.GetProcessesByName("steam").Length > 0;
        checks.Add(new DiagnosticCheck("Steam Process State", true,
            steamRunning ? "steam.exe is currently running (restart needed after repairs)" : "steam.exe is closed"));

        return checks;
    }

    public async Task<RepairActionResult> RepairSteamToolsArtifactsAsync(CancellationToken ct = default)
    {
        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            return new RepairActionResult(false, "Steam directory not found.", []);

        var stPluginDir = ConfigService.GetStPluginDir(steamRoot);
        var depotCacheDir = ConfigService.GetDepotCacheDir(steamRoot);
        var configDepotDir = Path.Combine(steamRoot, "config", "depotcache");
        Directory.CreateDirectory(stPluginDir);
        Directory.CreateDirectory(depotCacheDir);

        var sessionDir = _backups.CreateSessionDirectoryPath();
        var details = new List<string>();
        var fixedCount = 0;

        // 1. Move misplaced .lua files from depotcache -> stplug-in
        foreach (var misplaced in Directory.GetFiles(depotCacheDir, "*.lua"))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(misplaced);
            var target = Path.Combine(stPluginDir, name);
            _backups.BackupIfExists(misplaced, sessionDir, "depotcache-misplaced");
            if (File.Exists(target))
                _backups.BackupIfExists(target, sessionDir, "stplug-in");

            var bytes = await File.ReadAllBytesAsync(misplaced, ct).ConfigureAwait(false);
            if (ArtifactValidator.Validate(name, bytes).IsValid)
            {
                if (int.TryParse(Path.GetFileNameWithoutExtension(name), out var appId))
                    bytes = SteamInstallerService.EnsureAppIdRegisteredInLua(bytes, appId);

                await File.WriteAllBytesAsync(target, bytes, ct).ConfigureAwait(false);
                File.Delete(misplaced);
                details.Add($"Moved misplaced {name} from depotcache -> config\\stplug-in");
                fixedCount++;
            }
            else
            {
                File.Delete(misplaced);
                details.Add($"Quarantined invalid {name} from depotcache -> backups");
                fixedCount++;
            }
        }

        // 2. Quarantine corrupt manifests in depotcache
        foreach (var mfPath in Directory.GetFiles(depotCacheDir, "*.manifest"))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(mfPath);
            var len = new FileInfo(mfPath).Length;
            var head = new byte[Math.Min(64, (int)Math.Max(0, len))];
            if (len > 0)
            {
                using var fs = File.OpenRead(mfPath);
                _ = fs.Read(head, 0, head.Length);
            }

            if (!ArtifactValidator.Validate(name, head).IsValid)
            {
                _backups.BackupIfExists(mfPath, sessionDir, "corrupt-depotcache");
                File.Delete(mfPath);
                details.Add($"Removed corrupt manifest {name} (backed up first)");
                fixedCount++;
            }
        }

        // 3. Validate stplug-in .lua scripts, ensure addappid(), and fetch missing referenced manifests
        foreach (var luaPath in Directory.GetFiles(stPluginDir, "*.lua"))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(luaPath);
            var bytes = await File.ReadAllBytesAsync(luaPath, ct).ConfigureAwait(false);

            if (!ArtifactValidator.Validate(name, bytes).IsValid)
            {
                _backups.BackupIfExists(luaPath, sessionDir, "corrupt-stplug-in");
                File.Delete(luaPath);
                details.Add($"Removed corrupt Lua script {name} (backed up first)");
                fixedCount++;
                continue;
            }

            if (int.TryParse(Path.GetFileNameWithoutExtension(name), out var appId))
            {
                var updated = SteamInstallerService.EnsureAppIdRegisteredInLua(bytes, appId);
                if (!updated.SequenceEqual(bytes))
                {
                    _backups.BackupIfExists(luaPath, sessionDir, "stplug-in");
                    await File.WriteAllBytesAsync(luaPath, updated, ct).ConfigureAwait(false);
                    details.Add($"Added missing addappid({appId}) to {name}");
                    fixedCount++;
                    bytes = updated;
                }

                var text = Encoding.UTF8.GetString(bytes);
                foreach (Match m in SetManifestIdRegex().Matches(text))
                {
                    var depotStr = m.Groups[1].Value;
                    var mfName = $"{depotStr}_{m.Groups[2].Value}.manifest";
                    var mfTarget = Path.Combine(depotCacheDir, mfName);
                    var configMfTarget = Path.Combine(configDepotDir, mfName);

                    if (File.Exists(mfTarget))
                    {
                        if (Directory.Exists(configDepotDir) && !File.Exists(configMfTarget))
                        {
                            File.Copy(mfTarget, configMfTarget, overwrite: false);
                            details.Add($"Synced manifest {mfName} to config\\depotcache");
                            fixedCount++;
                        }
                        continue;
                    }

                    if (File.Exists(configMfTarget))
                    {
                        File.Copy(configMfTarget, mfTarget, overwrite: false);
                        details.Add($"Restored manifest {mfName} from config\\depotcache");
                        fixedCount++;
                        continue;
                    }

                    var fetchedBytes = await TryFetchMissingManifestAsync(appId, depotStr, mfName, ct).ConfigureAwait(false);
                    if (fetchedBytes is not null)
                    {
                        await File.WriteAllBytesAsync(mfTarget, fetchedBytes, ct).ConfigureAwait(false);
                        if (Directory.Exists(configDepotDir))
                            await File.WriteAllBytesAsync(configMfTarget, fetchedBytes, ct).ConfigureAwait(false);

                        details.Add($"Fetched missing manifest {mfName}");
                        fixedCount++;
                    }
                    else if (!IsSharedRedistDepot(depotStr))
                    {
                        details.Add($"Manifest {mfName} not hosted in upstream mirrors (may require re-loading latest Lua)");
                    }
                }
            }
        }

        _logger.Info("REPAIR", $"SteamTools artifact repair completed ({fixedCount} change(s)).");
        return new RepairActionResult(
            true,
            fixedCount > 0 ? $"Fixed {fixedCount} SteamTools artifact issue(s)." : "All SteamTools Lua & manifest files are already healthy.",
            details);
    }

    public static bool IsSharedRedistDepot(string depotIdText) =>
        int.TryParse(depotIdText, out var depotId) && depotId is >= 228980 and <= 228999;

    private async Task<byte[]?> TryFetchMissingManifestAsync(int appId, string depotId, string mfName, CancellationToken ct)
    {
        var candidateBranches = new List<string> { appId.ToString() };
        if (!string.Equals(depotId, appId.ToString(), StringComparison.OrdinalIgnoreCase))
            candidateBranches.Add(depotId);
        if (IsSharedRedistDepot(depotId) && !candidateBranches.Contains("228980", StringComparer.Ordinal))
            candidateBranches.Add("228980");

        foreach (var branch in candidateBranches)
        {
            var rawBase = _config.SourceUrls.ManifestHubRawBase.Replace("{appId}", branch).TrimEnd('/');
            var res = await _http.GetAsync($"{rawBase}/{mfName}", ct).ConfigureAwait(false);
            if (res.Success && res.Bytes is not null && ArtifactValidator.Validate(mfName, res.Bytes).IsValid)
                return res.Bytes;
        }

        return null;
    }

    public RepairActionResult ClearSteamAppAndWebCache(bool stopSteamFirst = true)
    {
        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            return new RepairActionResult(false, "Steam directory not found.", []);

        var details = new List<string>();
        if (stopSteamFirst)
        {
            KillSteamProcesses();
            details.Add("Stopped running Steam processes.");
        }

        var sessionDir = _backups.CreateSessionDirectoryPath();
        string[] cacheFiles =
        [
            Path.Combine(steamRoot, "appcache", "appinfo.vdf"),
            Path.Combine(steamRoot, "appcache", "packageinfo.vdf")
        ];

        foreach (var file in cacheFiles)
        {
            if (!File.Exists(file)) continue;
            try
            {
                _backups.BackupIfExists(file, sessionDir, "appcache");
                File.Delete(file);
                details.Add($"Cleared {file}");
            }
            catch (Exception ex)
            {
                details.Add($"Skipped locked file {Path.GetFileName(file)}: {ex.Message}");
            }
        }

        string[] cacheDirs =
        [
            Path.Combine(steamRoot, "appcache", "httpcache"),
            Path.Combine(steamRoot, "config", "htmlcache")
        ];

        foreach (var dir in cacheDirs)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                Directory.Delete(dir, recursive: true);
                details.Add($"Cleared directory {dir}");
            }
            catch (Exception ex)
            {
                details.Add($"Partial clear {Path.GetFileName(dir)}: {ex.Message}");
            }
        }

        _logger.Info("REPAIR", $"Cleared Steam appcache/httpcache ({details.Count} step(s)).");
        return new RepairActionResult(true, "Cleared Steam library & browser caches. Launch Steam to rebuild.", details);
    }

    public RepairActionResult RestartSteam()
    {
        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        var steamExe = Path.Combine(steamRoot, "steam.exe");
        if (!File.Exists(steamExe))
            return new RepairActionResult(false, $"steam.exe not found at {steamExe}", []);

        KillSteamProcesses();
        Thread.Sleep(700);
        Process.Start(new ProcessStartInfo(steamExe) { WorkingDirectory = steamRoot, UseShellExecute = true });
        _logger.Info("REPAIR", $"Restarted Steam ({steamExe})");
        return new RepairActionResult(true, "Restarted Steam cleanly.", [steamExe]);
    }

    public RepairActionResult FlushSteamConfigProtocol()
    {
        try
        {
            Process.Start(new ProcessStartInfo("steam://flushconfig") { UseShellExecute = true });
            _logger.Info("REPAIR", "Triggered steam://flushconfig");
            return new RepairActionResult(true, "Triggered steam://flushconfig in Steam.", ["steam://flushconfig"]);
        }
        catch (Exception ex)
        {
            return new RepairActionResult(false, $"Failed launching steam://flushconfig ({ex.Message}).", []);
        }
    }

    public RepairActionResult AddDefenderExclusion()
    {
        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            return new RepairActionResult(false, "Steam directory not found.", []);

        try
        {
            var psi = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -Command \"Add-MpPreference -ExclusionPath '{steamRoot.Replace("'", "''")}'\"")
            {
                Verb = "runas",
                UseShellExecute = true
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(15000);
            var ok = proc is not null && proc.ExitCode == 0;
            _logger.Info("REPAIR", $"Defender exclusion for {steamRoot}: exit={proc?.ExitCode}");
            return ok
                ? new RepairActionResult(true, $"Added Windows Defender exclusion for {steamRoot}.", [steamRoot])
                : new RepairActionResult(false, "Defender exclusion did not complete (UAC declined or policy restricted).", []);
        }
        catch (Exception ex)
        {
            return new RepairActionResult(false, $"Defender exclusion cancelled or failed ({ex.Message}).", []);
        }
    }

    public async Task<RepairActionResult> RepairSteamToolsLoaderAsync(CancellationToken ct = default)
    {
        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            return new RepairActionResult(false, "Steam directory not found.", []);

        var details = new List<string>();
        var steamCfg = Path.Combine(steamRoot, "steam.cfg");
        if (File.Exists(steamCfg))
        {
            var bak = _backups.BackupIfExists(steamCfg, _backups.CreateSessionDirectoryPath(), "root");
            if (bak is not null) details.Add($"Backed up steam.cfg -> {bak}");
        }

        const string releaseApi = "https://api.github.com/repos/Shadowclutch/opensteamtool-installer/releases/latest";
        var relRes = await _http.GetAsync(releaseApi, ct).ConfigureAwait(false);
        if (!relRes.Success || relRes.Bytes is null)
            return new RepairActionResult(false, $"Could not fetch SteamTools installer release ({relRes.ErrorMessage}).", details);

        string? ostUrl = null;
        try
        {
            using var doc = JsonDocument.Parse(relRes.Bytes);
            if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var np) ? np.GetString() : null;
                    if (name is not null && name.Equals("ost.zip", StringComparison.OrdinalIgnoreCase))
                    {
                        ostUrl = a.TryGetProperty("browser_download_url", out var dp) ? dp.GetString() : null;
                        break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            return new RepairActionResult(false, $"Failed parsing release metadata: {ex.Message}", details);
        }

        if (string.IsNullOrWhiteSpace(ostUrl))
            return new RepairActionResult(false, "ost.zip not found in latest SteamTools installer release.", details);

        var zipRes = await _http.GetAsync(ostUrl, ct).ConfigureAwait(false);
        if (!zipRes.Success || zipRes.Bytes is null || zipRes.Bytes.Length < 22)
            return new RepairActionResult(false, $"Failed downloading SteamTools loader ({zipRes.ErrorMessage}).", details);

        KillSteamProcesses();
        var sessionDir = _backups.CreateSessionDirectoryPath();

        using var ms = new MemoryStream(zipRes.Bytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var dest = Path.GetFullPath(Path.Combine(steamRoot, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!dest.StartsWith(Path.GetFullPath(steamRoot), StringComparison.OrdinalIgnoreCase))
                continue;

            _backups.BackupIfExists(dest, sessionDir, "steamtools-loader");
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
            details.Add($"Installed {dest}");
        }

        _logger.Info("REPAIR", $"Repaired SteamTools loader in {steamRoot} ({details.Count} files).");
        return new RepairActionResult(true, "Installed/repaired SteamTools loader files in Steam directory.", details);
    }

    public async Task<RepairActionResult> FixGameError54Async(int appId, CancellationToken ct = default)
    {
        if (appId <= 0)
            return new RepairActionResult(false, "Enter or select a valid AppID first.", []);

        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        var gameDir = LocateGameInstallFolder(steamRoot, appId);
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return new RepairActionResult(false, $"Installed game folder for AppID {appId} not found in Steam libraries.", []);

        var candidates = Directory.GetFiles(gameDir, "*.exe", SearchOption.AllDirectories)
            .Where(p =>
            {
                var n = Path.GetFileName(p).ToLowerInvariant();
                return !SkipExePatterns.Any(skip => n.Contains(skip, StringComparison.Ordinal));
            })
            .ToList();

        if (candidates.Count == 0)
            return new RepairActionResult(false, $"No candidate game executables found in {gameDir}.", []);

        var steamlessDir = Path.Combine(_downloadRoot, "tools", "Steamless");
        var steamlessExe = Path.Combine(steamlessDir, "Steamless.CLI.exe");
        if (!File.Exists(steamlessExe))
        {
            const string steamlessUrl = "https://github.com/atom0s/Steamless/releases/download/v3.1.0.5/Steamless.v3.1.0.5.-.by.atom0s.zip";
            var res = await _http.GetAsync(steamlessUrl, ct).ConfigureAwait(false);
            if (!res.Success || res.Bytes is null)
                return new RepairActionResult(false, $"Failed downloading Steamless CLI ({res.ErrorMessage}).", []);

            Directory.CreateDirectory(steamlessDir);
            using var ms = new MemoryStream(res.Bytes);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            zip.ExtractToDirectory(steamlessDir, overwriteFiles: true);
        }

        if (!File.Exists(steamlessExe))
            return new RepairActionResult(false, "Steamless.CLI.exe missing after extraction.", []);

        var sessionDir = _backups.CreateSessionDirectoryPath();
        var details = new List<string>();
        var unpacked = 0;

        foreach (var exe in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var psi = new ProcessStartInfo(steamlessExe, $"\"{exe}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc is not null)
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);

            var unpackedPath = exe + ".unpacked.exe";
            if (File.Exists(unpackedPath))
            {
                _backups.BackupIfExists(exe, sessionDir, $"error54-{appId}");
                File.Move(unpackedPath, exe, overwrite: true);
                details.Add($"Unpacked Steam DRM: {exe}");
                unpacked++;
            }
            else
            {
                details.Add($"Unchanged (no SteamStub DRM): {Path.GetFileName(exe)}");
            }
        }

        return new RepairActionResult(true,
            unpacked > 0 ? $"Unpacked {unpacked} executable(s) for AppID {appId}." : $"Scanned {candidates.Count} executable(s); none needed unpacking.",
            details);
    }

    public static string? LocateGameInstallFolder(string steamRoot, int appId)
    {
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            return null;

        var libs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamRoot };
        var vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdfPath))
        {
            var vdfText = File.ReadAllText(vdfPath);
            foreach (Match m in VdfPathRegex().Matches(vdfText))
            {
                var clean = m.Groups[1].Value.Replace(@"\\", @"\");
                if (Directory.Exists(clean)) libs.Add(clean);
            }
        }

        foreach (var lib in libs)
        {
            var acfPath = Path.Combine(lib, "steamapps", $"appmanifest_{appId}.acf");
            if (!File.Exists(acfPath)) continue;

            var acfText = File.ReadAllText(acfPath);
            var match = AcfInstallDirRegex().Match(acfText);
            if (!match.Success) continue;

            var candidate = Path.Combine(lib, "steamapps", "common", match.Groups[1].Value);
            if (Directory.Exists(candidate))
                return candidate;
        }

        return null;
    }

    private static void KillSteamProcesses()
    {
        foreach (var procName in new[] { "steam", "steamwebhelper" })
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(3000);
                }
                catch
                {
                    // Ignore inaccessible processes.
                }
            }
        }
    }
}
