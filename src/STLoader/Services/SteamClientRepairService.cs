using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Diagnoses and repairs Steam client startup, DLL, compatibility, cache, service,
/// protocol, manifest, and network issues using official client self-repair paths.
/// </summary>
public sealed partial class SteamClientRepairService
{
    private const string AppCompatLayersSubKey = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    private const string SteamUrlProtocolSubKey = @"Software\Classes\steam";
    private const ushort PeMachineX86 = 0x014C;
    private const ushort PeMachineX64 = 0x8664;

    private static readonly string[] SteamProcessNames =
    [
        "steam",
        "steamwebhelper",
        "GameOverlayUI",
        "steamerrorreporter",
        "steamerrorreporter64"
    ];

    private static readonly string[] CoreClientDlls =
    [
        "steamui.dll",
        "steamclient.dll",
        "steamclient64.dll",
        "tier0_s64.dll",
        "vstdlib_s64.dll",
        "SDL3.dll"
    ];

    private static readonly string[] SystemDllOverrideNames =
    [
        "dwmapi.dll",
        "xinput1_4.dll",
        "version.dll",
        "winmm.dll",
        "wsock32.dll",
        "dinput8.dll"
    ];

    private readonly AppConfig _config;
    private readonly BackupService _backups;
    private readonly AppLogger _logger;
    private readonly Func<string, IReadOnlyCollection<string>> _libraryFoldersProvider;

    [GeneratedRegex(@"^\s*""?[0-9a-zA-Z_]+""?", RegexOptions.Compiled)]
    private static partial Regex NonEmptyLineRegex();

    public SteamClientRepairService(
        AppConfig config,
        BackupService backups,
        AppLogger logger,
        Func<string, IReadOnlyCollection<string>> libraryFoldersProvider)
    {
        _config = config;
        _backups = backups;
        _logger = logger;
        _libraryFoldersProvider = libraryFoldersProvider;
    }

    /// <summary>
    /// Runs core Steam client health diagnostics covering steamui.dll, PE architecture,
    /// compatibility shims, update staging, service state, VC++ runtimes, disk space,
    /// URL protocol registration, caches, and config integrity.
    /// </summary>
    public List<DiagnosticCheck> DiagnoseClient(string steamRoot)
    {
        var checks = new List<DiagnosticCheck>();

        // 1. Core DLLs & PE architecture match against steam.exe (diagnoses Failed to load steamui.dll)
        checks.Add(CheckCoreClientBinaries(steamRoot));

        // 1b. Non-Valve Windows system DLL overrides in Steam root (can hijack SteamUI.dll / SDL3.dll imports)
        checks.Add(CheckSystemDllOverrides(steamRoot));

        // 2. Unclean shutdown marker (.crash)
        var crashFile = Path.Combine(steamRoot, ".crash");
        checks.Add(new DiagnosticCheck(
            "Unclean Shutdown Marker",
            !File.Exists(crashFile),
            File.Exists(crashFile)
                ? ".crash file present in Steam root (previous session crashed or exited abruptly)"
                : "No .crash marker present",
            DiagnosticSeverity.Warning));

        // 3. Windows AppCompatFlags\Layers entries targeting steam.exe
        var compatFlags = FindSteamCompatFlags(steamRoot);
        var hasRiskyCompat = compatFlags.Any(f =>
            f.Value.Contains("WIN8", StringComparison.OrdinalIgnoreCase) ||
            f.Value.Contains("WIN7", StringComparison.OrdinalIgnoreCase) ||
            f.Value.Contains("WINXP", StringComparison.OrdinalIgnoreCase) ||
            f.Value.Contains("VISTA", StringComparison.OrdinalIgnoreCase) ||
            f.Value.Contains("RUNASADMIN", StringComparison.OrdinalIgnoreCase));
        checks.Add(new DiagnosticCheck(
            "Compatibility Mode Flags",
            compatFlags.Count == 0,
            compatFlags.Count == 0
                ? "No compatibility overrides on steam.exe"
                : string.Join("; ", compatFlags.Select(f => $"{f.Hive}: {f.Value}")),
            hasRiskyCompat ? DiagnosticSeverity.Critical : DiagnosticSeverity.Warning));

        // 4. Update staging folder (package\beta, package\tmp, truncated files)
        checks.Add(CheckUpdateStaging(steamRoot));

        // 5. Steam library paths, loginusers.vdf, and appmanifest_*.acf syntax
        checks.Add(CheckAdditionalConfigs(steamRoot));
        checks.Add(CheckDeadLibraryPaths(steamRoot));

        // 6. Download / temp / ClientRegistry.blob caches
        checks.Add(CheckDownloadAndTempCaches(steamRoot));

        // 7. Steam drive free space
        checks.Add(CheckDriveFreeSpace(steamRoot));

        // 8. System-level checks on Windows
        if (OperatingSystem.IsWindows())
        {
            checks.Add(CheckVcRedistRuntimes());
            checks.Add(CheckSteamClientService());
            checks.Add(CheckSteamUrlProtocol(steamRoot));
        }

        // 9. Stuck Steam helper processes
        var running = GetRunningSteamProcesses();
        checks.Add(new DiagnosticCheck(
            "Steam Helper Processes",
            running.Count == 0,
            running.Count == 0
                ? "No lingering Steam processes"
                : $"Running: {string.Join(", ", running)}",
            DiagnosticSeverity.Info));

        return checks;
    }

    /// <summary>
    /// Reads the PE COFF machine type from a Windows executable or DLL header.
    /// Returns 0 if the file is missing, unreadable, truncated, or lacks a valid MZ/PE signature.
    /// </summary>
    public static ushort ReadPeMachineType(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length < 128)
                return 0;

            Span<byte> dos = stackalloc byte[64];
            using var fs = File.OpenRead(filePath);
            if (fs.Read(dos) < 64 || dos[0] != (byte)'M' || dos[1] != (byte)'Z')
                return 0;

            var peOffset = BitConverter.ToInt32(dos.Slice(0x3C, 4));
            if (peOffset < 64 || peOffset + 6 > info.Length)
                return 0;

            fs.Position = peOffset;
            Span<byte> pe = stackalloc byte[6];
            if (fs.Read(pe) < 6 || pe[0] != (byte)'P' || pe[1] != (byte)'E' || pe[2] != 0 || pe[3] != 0)
                return 0;

            return BitConverter.ToUInt16(pe.Slice(4, 2));
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// Fixes "Failed to load steamui.dll" and common Steam startup failures: stops lingering
    /// processes, removes AppCompatFlags shims on steam.exe, clears .crash / package\beta /
    /// package\tmp / zero-byte package files / steam.cfg inhibit flags, and removes corrupt or
    /// mismatched steamui.dll (or forces a clean re-download of core client binaries when requested).
    /// </summary>
    public RepairActionResult RepairSteamStartupAndUiDll(bool forceCoreRedownload = false, bool relaunchSteam = true)
    {
        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            return new RepairActionResult(false, "Steam directory not found.", []);

        var steamExe = Path.Combine(steamRoot, "steam.exe");
        var details = new List<string>();
        var sessionDir = _backups.CreateSessionDirectoryPath();
        var fixes = 0;

        // 1. Stop Steam processes so DLLs and package files are unlocked.
        var stopped = StopAllSteamProcesses();
        if (stopped > 0)
            details.Add($"Stopped {stopped} running Steam process(es).");

        // 2. Remove compatibility mode overrides (WIN8RTM, WIN7RTM, RUNASADMIN, etc.).
        if (OperatingSystem.IsWindows())
        {
            var compatRes = ClearSteamCompatibilityFlags(steamRoot);
            details.AddRange(compatRes.Details);
            if (compatRes.Succeeded && compatRes.Details.Any(d => d.StartsWith("Removed ", StringComparison.Ordinal)))
                fixes++;
        }

        // 3. Remove .crash marker
        var crashFile = Path.Combine(steamRoot, ".crash");
        if (TryBackupAndDeleteFile(crashFile, sessionDir, "steam-crash", details))
            fixes++;

        // 4. Clean steam.cfg BootStrapperInhibitAll lines
        var steamCfg = Path.Combine(steamRoot, "steam.cfg");
        if (File.Exists(steamCfg))
        {
            try
            {
                var lines = File.ReadAllLines(steamCfg);
                if (lines.Any(l => l.Contains("BootStrapperInhibitAll", StringComparison.OrdinalIgnoreCase)))
                {
                    _backups.BackupIfExists(steamCfg, sessionDir, "steam-cfg");
                    var cleaned = lines.Where(l => !l.Contains("BootStrapperInhibitAll", StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (cleaned.All(string.IsNullOrWhiteSpace))
                        File.Delete(steamCfg);
                    else
                        File.WriteAllLines(steamCfg, cleaned);
                    details.Add("Removed BootStrapperInhibitAll from steam.cfg (backed up).");
                    fixes++;
                }
            }
            catch (Exception ex)
            {
                details.Add($"Could not update steam.cfg: {ex.Message}");
            }
        }

        // 5. Clean update staging (package\beta, package\tmp, truncated files, or full package\ on force repair)
        var packageDir = Path.Combine(steamRoot, "package");
        if (Directory.Exists(packageDir))
        {
            var betaFile = Path.Combine(packageDir, "beta");
            if (TryBackupAndDeleteFile(betaFile, sessionDir, "package", details))
                fixes++;

            var tmpDir = Path.Combine(packageDir, "tmp");
            if (TryDeleteDirectory(tmpDir, details))
                fixes++;

            foreach (var file in Directory.GetFiles(packageDir))
            {
                var fi = new FileInfo(file);
                if (fi.Length == 0 && TryBackupAndDeleteFile(file, sessionDir, "package-zero", details))
                    fixes++;
            }

            if (forceCoreRedownload)
            {
                var pkgBackup = Path.Combine(sessionDir, "package-manifest-clean");
                Directory.CreateDirectory(pkgBackup);
                var removedCount = 0;
                foreach (var file in Directory.GetFiles(packageDir))
                {
                    try
                    {
                        var dest = Path.Combine(pkgBackup, Path.GetFileName(file));
                        File.Copy(file, dest, overwrite: true);
                        File.Delete(file);
                        removedCount++;
                    }
                    catch (Exception ex)
                    {
                        details.Add($"Skipped locked package file {Path.GetFileName(file)}: {ex.Message}");
                    }
                }
                if (removedCount > 0)
                {
                    details.Add($"Backed up and cleared {removedCount} cached file(s) in package\\ for fresh download.");
                    fixes++;
                }
            }
        }

        // 6. Inspect steam.exe & steamui.dll PE headers; remove broken/mismatched steamui.dll (or force redownload).
        var exeArch = File.Exists(steamExe) ? ReadPeMachineType(steamExe) : (ushort)0;
        var steamUiPath = Path.Combine(steamRoot, "steamui.dll");
        var uiArch = File.Exists(steamUiPath) ? ReadPeMachineType(steamUiPath) : (ushort)0;
        var uiBroken = File.Exists(steamUiPath) && (uiArch == 0 || (exeArch != 0 && uiArch != exeArch));

        // 5b. Disable non-Valve system DLL overrides (e.g. dwmapi.dll, xinput1_4.dll) that break SteamUI.dll loading.
        // Leaves hid.dll untouched. Renames in place so no extra copy is created.
        fixes += TryDisableConflictingSystemDllOverrides(steamRoot, details);

        if (uiBroken || (forceCoreRedownload && File.Exists(steamUiPath)))
        {
            if (TryBackupAndDeleteFile(steamUiPath, sessionDir, "core-dlls", details))
            {
                details.Add(uiBroken
                    ? $"Removed invalid/mismatched steamui.dll (exe=0x{exeArch:X4}, dll=0x{uiArch:X4})."
                    : "Removed steamui.dll so Steam downloads a fresh verified copy.");
                fixes++;
            }
        }
        else if (!File.Exists(steamUiPath))
        {
            details.Add("steamui.dll is missing; Steam will download a fresh copy on launch.");
            fixes++;
        }

        if (forceCoreRedownload)
        {
            // Clear stale appcache files so the client rebuilds clean indexes alongside core binaries.
            foreach (var rel in new[] { Path.Combine("appcache", "appinfo.vdf"), Path.Combine("appcache", "packageinfo.vdf") })
            {
                if (TryBackupAndDeleteFile(Path.Combine(steamRoot, rel), sessionDir, "appcache", details))
                    fixes++;
            }
        }

        // 7. Re-register steam:// protocol if needed
        if (OperatingSystem.IsWindows() && File.Exists(steamExe))
        {
            var proto = RepairSteamUrlProtocol();
            if (proto.Details.Count > 0)
                details.AddRange(proto.Details);
        }

        // 8. Relaunch Steam so bootstrapper pulls any missing/replaced official files
        if (relaunchSteam && File.Exists(steamExe))
        {
            try
            {
                Thread.Sleep(500);
                var psi = new ProcessStartInfo(steamExe, "-clearbeta")
                {
                    WorkingDirectory = steamRoot,
                    UseShellExecute = true
                };
                Process.Start(psi);
                details.Add("Launched steam.exe -clearbeta to verify and restore core files.");
            }
            catch (Exception ex)
            {
                details.Add($"Could not auto-launch steam.exe: {ex.Message}");
            }
        }

        var summary = forceCoreRedownload
            ? $"Core repair complete ({fixes} step(s)). Steam will re-download verified files on launch."
            : fixes > 0
                ? $"Applied {fixes} startup / steamui.dll repair step(s)."
                : "Startup files looked clean; cleared locks and relaunched Steam if requested.";

        _logger.Info("REPAIR", summary);
        return new RepairActionResult(true, summary, details);
    }

    /// <summary>
    /// Removes Windows compatibility mode overrides (such as WIN8RTM or RUNASADMIN) on steam.exe.
    /// Cleans HKCU directly and elevates only if HKLM also contains an entry.
    /// </summary>
    public RepairActionResult ClearSteamCompatibilityFlags(string? steamRootOverride = null)
    {
        if (!OperatingSystem.IsWindows())
            return new RepairActionResult(false, "Compatibility flag cleanup is Windows-only.", []);

        var steamRoot = ConfigService.NormalizePath(steamRootOverride ?? _config.SteamPath);
        var details = new List<string>();
        var removedHkcu = 0;

        try
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey(AppCompatLayersSubKey, writable: true);
            if (hkcu is not null)
            {
                foreach (var name in hkcu.GetValueNames())
                {
                    if (!IsSteamExeRegistryPath(name, steamRoot))
                        continue;

                    var oldVal = hkcu.GetValue(name)?.ToString() ?? string.Empty;
                    hkcu.DeleteValue(name, throwOnMissingValue: false);
                    details.Add($"Removed HKCU compat flag on {name} (was: {oldVal}).");
                    removedHkcu++;
                }
            }
        }
        catch (Exception ex)
        {
            details.Add($"Failed updating HKCU compatibility flags: {ex.Message}");
        }

        var hklmNames = new List<string>();
        try
        {
            using var hklm = Registry.LocalMachine.OpenSubKey(AppCompatLayersSubKey, writable: false);
            if (hklm is not null)
            {
                foreach (var name in hklm.GetValueNames())
                {
                    if (IsSteamExeRegistryPath(name, steamRoot))
                        hklmNames.Add(name);
                }
            }
        }
        catch
        {
            // Read failure is non-fatal.
        }

        if (hklmNames.Count > 0)
        {
            try
            {
                var cmdParts = hklmNames.Select(n =>
                    $"Remove-ItemProperty -Path 'HKLM:\\{AppCompatLayersSubKey}' -Name '{n.Replace("'", "''")}' -ErrorAction SilentlyContinue");
                var psi = new ProcessStartInfo("powershell.exe",
                    $"-NoProfile -ExecutionPolicy Bypass -Command \"{string.Join("; ", cmdParts)}\"")
                {
                    Verb = "runas",
                    UseShellExecute = true
                };
                using var proc = Process.Start(psi);
                proc?.WaitForExit(15000);
                if (proc is not null && proc.ExitCode == 0)
                    details.Add($"Removed {hklmNames.Count} HKLM compat flag(s) on steam.exe.");
                else
                    details.Add("HKLM compat flags still present (UAC declined or policy restricted).");
            }
            catch (Exception ex)
            {
                details.Add($"Could not clear HKLM compat flags: {ex.Message}");
            }
        }

        var summary = removedHkcu > 0 || hklmNames.Count > 0
            ? $"Cleared steam.exe compatibility flags ({removedHkcu} HKCU, {hklmNames.Count} HKLM checked)."
            : "No compatibility overrides were set on steam.exe.";
        return new RepairActionResult(true, summary, details);
    }

    /// <summary>
    /// Runs Steam's built-in SteamService.exe /repair command (elevated) to fix Steam Client Service issues.
    /// </summary>
    public RepairActionResult RepairSteamClientService()
    {
        if (!OperatingSystem.IsWindows())
            return new RepairActionResult(false, "Steam Client Service repair is Windows-only.", []);

        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        var serviceExe = Path.Combine(steamRoot, "bin", "SteamService.exe");
        if (!File.Exists(serviceExe))
            return new RepairActionResult(false, $"SteamService.exe not found at {serviceExe}.", []);

        try
        {
            var psi = new ProcessStartInfo(serviceExe, "/repair")
            {
                WorkingDirectory = Path.GetDirectoryName(serviceExe)!,
                Verb = "runas",
                UseShellExecute = true
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(30000);
            var ok = proc is not null && proc.ExitCode == 0;
            _logger.Info("REPAIR", $"SteamService.exe /repair exit={proc?.ExitCode}");
            return ok
                ? new RepairActionResult(true, "Repaired Steam Client Service.", [serviceExe])
                : new RepairActionResult(false, $"Steam Client Service repair exited with code {proc?.ExitCode} (or UAC declined).", [serviceExe]);
        }
        catch (Exception ex)
        {
            return new RepairActionResult(false, $"SteamService repair cancelled or failed ({ex.Message}).", []);
        }
    }

    /// <summary>
    /// Clears Steam download staging, temp, and ClientRegistry.blob caches across all library folders
    /// without deleting installed games or save data.
    /// </summary>
    public RepairActionResult ClearSteamDownloadCache(bool stopSteamFirst = true)
    {
        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            return new RepairActionResult(false, "Steam directory not found.", []);

        var details = new List<string>();
        if (stopSteamFirst)
        {
            var stopped = StopAllSteamProcesses();
            if (stopped > 0) details.Add($"Stopped {stopped} running Steam process(es).");
        }

        var cleared = 0;
        foreach (var lib in _libraryFoldersProvider(steamRoot))
        {
            if (TryClearDirectoryContents(Path.Combine(lib, "steamapps", "downloading"), details))
                cleared++;
            if (TryClearDirectoryContents(Path.Combine(lib, "steamapps", "temp"), details))
                cleared++;
        }

        if (TryDeleteDirectory(Path.Combine(steamRoot, "package", "tmp"), details))
            cleared++;

        var sessionDir = _backups.CreateSessionDirectoryPath();
        if (TryBackupAndDeleteFile(Path.Combine(steamRoot, "ClientRegistry.blob"), sessionDir, "root", details))
            cleared++;

        return new RepairActionResult(
            true,
            cleared > 0 ? $"Cleared {cleared} download/staging cache location(s)." : "Download caches are already empty.",
            details);
    }

    /// <summary>
    /// Clears Steam CEF browser caches and shader caches without removing games or sign-in tokens.
    /// </summary>
    public RepairActionResult ClearWebAndShaderCache(bool stopSteamFirst = true)
    {
        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            return new RepairActionResult(false, "Steam directory not found.", []);

        var details = new List<string>();
        if (stopSteamFirst)
        {
            var stopped = StopAllSteamProcesses();
            if (stopped > 0) details.Add($"Stopped {stopped} running Steam process(es).");
        }

        var cleared = 0;
        if (TryDeleteDirectory(Path.Combine(steamRoot, "config", "htmlcache"), details)) cleared++;
        if (TryDeleteDirectory(Path.Combine(steamRoot, "appcache", "httpcache"), details)) cleared++;

        foreach (var lib in _libraryFoldersProvider(steamRoot))
        {
            if (TryClearDirectoryContents(Path.Combine(lib, "steamapps", "shadercache"), details))
                cleared++;
        }

        return new RepairActionResult(
            true,
            cleared > 0 ? $"Cleared {cleared} browser/shader cache location(s)." : "Browser and shader caches are already clean.",
            details);
    }

    /// <summary>
    /// Cleans .crash markers, package\beta opt-in, package\tmp, and backs up malformed VDF/ACF files
    /// (restoring valid .bak siblings when available).
    /// </summary>
    public RepairActionResult RepairCorruptConfigsAndCrashes()
    {
        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            return new RepairActionResult(false, "Steam directory not found.", []);

        var details = new List<string>();
        var sessionDir = _backups.CreateSessionDirectoryPath();
        var fixes = 0;

        if (TryBackupAndDeleteFile(Path.Combine(steamRoot, ".crash"), sessionDir, "steam-crash", details)) fixes++;
        if (TryBackupAndDeleteFile(Path.Combine(steamRoot, "package", "beta"), sessionDir, "package", details)) fixes++;
        if (TryDeleteDirectory(Path.Combine(steamRoot, "package", "tmp"), details)) fixes++;

        string[] vdfCandidates =
        [
            Path.Combine(steamRoot, "config", "config.vdf"),
            Path.Combine(steamRoot, "config", "loginusers.vdf"),
            Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf")
        ];

        foreach (var vdf in vdfCandidates)
        {
            if (!File.Exists(vdf)) continue;
            if (IsVdfFileValid(vdf)) continue;

            _backups.BackupIfExists(vdf, sessionDir, "corrupt-vdf");
            var bakCandidate = vdf + ".bak";
            if (File.Exists(bakCandidate) && IsVdfFileValid(bakCandidate))
            {
                File.Copy(bakCandidate, vdf, overwrite: true);
                details.Add($"Restored valid backup for {Path.GetFileName(vdf)} from .bak.");
                fixes++;
            }
            else
            {
                File.Delete(vdf);
                details.Add($"Backed up and removed malformed {Path.GetFileName(vdf)} so Steam rebuilds it cleanly.");
                fixes++;
            }
        }

        // Flag/back up malformed appmanifest_*.acf files without deleting installed game data.
        foreach (var lib in _libraryFoldersProvider(steamRoot))
        {
            var steamApps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(steamApps)) continue;
            foreach (var acf in Directory.GetFiles(steamApps, "appmanifest_*.acf"))
            {
                if (IsVdfFileValid(acf)) continue;
                _backups.BackupIfExists(acf, sessionDir, "corrupt-acf");
                File.Delete(acf);
                details.Add($"Backed up and removed malformed {Path.GetFileName(acf)} (run Verify/Install in Steam to re-index).");
                fixes++;
            }
        }

        return new RepairActionResult(
            true,
            fixes > 0 ? $"Cleaned {fixes} crash/temp/config issue(s)." : "No crash markers or malformed configs found.",
            details);
    }

    /// <summary>
    /// Registers the per-user steam:// URL protocol pointing to the configured steam.exe.
    /// </summary>
    public RepairActionResult RepairSteamUrlProtocol()
    {
        if (!OperatingSystem.IsWindows())
            return new RepairActionResult(false, "URL protocol repair is Windows-only.", []);

        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        var steamExe = Path.Combine(steamRoot, "steam.exe");
        if (!File.Exists(steamExe))
            return new RepairActionResult(false, $"steam.exe not found at {steamExe}.", []);

        try
        {
            using var rootKey = Registry.CurrentUser.CreateSubKey(SteamUrlProtocolSubKey);
            rootKey.SetValue(string.Empty, "URL:steam protocol");
            rootKey.SetValue("URL Protocol", string.Empty);

            using var iconKey = rootKey.CreateSubKey("DefaultIcon");
            iconKey.SetValue(string.Empty, $"{steamExe},0");

            using var cmdKey = rootKey.CreateSubKey(@"shell\open\command");
            cmdKey.SetValue(string.Empty, $"\"{steamExe}\" -- \"%1\"");

            _logger.Info("REPAIR", $"Registered steam:// protocol -> {steamExe}");
            return new RepairActionResult(true, "Repaired steam:// URL protocol handler.", [$"steam:// -> \"{steamExe}\" -- \"%1\""]);
        }
        catch (Exception ex)
        {
            return new RepairActionResult(false, $"Failed registering steam:// protocol ({ex.Message}).", []);
        }
    }

    /// <summary>
    /// Flushes the Windows DNS resolver cache and checks reachability to Steam's update CDN.
    /// </summary>
    public async Task<RepairActionResult> FlushNetworkAndDnsAsync(CancellationToken ct = default)
    {
        var details = new List<string>();
        try
        {
            var psi = new ProcessStartInfo("ipconfig", "/flushdns")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            if (proc is not null)
            {
                var stdout = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                details.Add(string.IsNullOrWhiteSpace(stdout) ? $"ipconfig /flushdns exit={proc.ExitCode}" : stdout.Trim());
            }
        }
        catch (Exception ex)
        {
            details.Add($"DNS flush failed: {ex.Message}");
        }

        // Quick reachability check against official Steam update host
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            using var resp = await client.GetAsync("https://client-update.fastly.steamstatic.com/steam_client_win64", ct).ConfigureAwait(false);
            details.Add($"Steam update CDN check: HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})");
        }
        catch (Exception ex)
        {
            details.Add($"Steam update CDN unreachable: {ex.Message}");
        }

        return new RepairActionResult(true, "Flushed DNS cache and tested Steam CDN connectivity.", details);
    }

    /// <summary>
    /// Adds inbound and outbound Windows Defender Firewall allow rules for steam.exe and steamwebhelper.exe.
    /// </summary>
    public RepairActionResult AddSteamFirewallRules()
    {
        if (!OperatingSystem.IsWindows())
            return new RepairActionResult(false, "Firewall rules are Windows-only.", []);

        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        var steamExe = Path.Combine(steamRoot, "steam.exe");
        if (!File.Exists(steamExe))
            return new RepairActionResult(false, $"steam.exe not found at {steamExe}.", []);

        var helperCandidates = new[]
        {
            Path.Combine(steamRoot, "bin", "cef", "cef.win7x64", "steamwebhelper.exe"),
            Path.Combine(steamRoot, "bin", "cef", "cef.win64", "steamwebhelper.exe")
        };
        var helperExe = helperCandidates.FirstOrDefault(File.Exists);

        var commands = new List<string>
        {
            $"netsh advfirewall firewall delete rule name=\"Steam (STLoader Repair)\" >$null 2>&1",
            $"netsh advfirewall firewall add rule name=\"Steam (STLoader Repair)\" dir=in action=allow program=\"{steamExe}\" enable=yes",
            $"netsh advfirewall firewall add rule name=\"Steam (STLoader Repair)\" dir=out action=allow program=\"{steamExe}\" enable=yes"
        };

        if (helperExe is not null)
        {
            commands.Add($"netsh advfirewall firewall delete rule name=\"Steam WebHelper (STLoader Repair)\" >$null 2>&1");
            commands.Add($"netsh advfirewall firewall add rule name=\"Steam WebHelper (STLoader Repair)\" dir=in action=allow program=\"{helperExe}\" enable=yes");
            commands.Add($"netsh advfirewall firewall add rule name=\"Steam WebHelper (STLoader Repair)\" dir=out action=allow program=\"{helperExe}\" enable=yes");
        }

        try
        {
            var script = string.Join("; ", commands);
            var psi = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -Command \"{script.Replace("\"", "\\\"")}\"")
            {
                Verb = "runas",
                UseShellExecute = true
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(20000);
            var ok = proc is not null && proc.ExitCode == 0;
            return ok
                ? new RepairActionResult(true, "Added Windows Firewall allow rules for Steam.", [steamExe, .. (helperExe is null ? [] : new[] { helperExe })])
                : new RepairActionResult(false, "Firewall rule update did not complete (UAC declined or policy restricted).", []);
        }
        catch (Exception ex)
        {
            return new RepairActionResult(false, $"Firewall rule update failed ({ex.Message}).", []);
        }
    }

    /// <summary>
    /// Force-stops all running Steam client and helper processes to release locked files.
    /// </summary>
    public RepairActionResult ForceStopSteam()
    {
        var count = StopAllSteamProcesses();
        return new RepairActionResult(
            true,
            count > 0 ? $"Stopped {count} Steam process(es)." : "No running Steam processes found.",
            count > 0 ? [$"Terminated {count} process(es)."] : []);
    }

    /// <summary>
    /// Launches steam.exe with optional troubleshooting arguments (such as CEF safe UI flags).
    /// </summary>
    public RepairActionResult LaunchSteamWithArgs(string args, string label)
    {
        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        var steamExe = Path.Combine(steamRoot, "steam.exe");
        if (!File.Exists(steamExe))
            return new RepairActionResult(false, $"steam.exe not found at {steamExe}.", []);

        try
        {
            StopAllSteamProcesses();
            Thread.Sleep(700);
            var psi = new ProcessStartInfo(steamExe, args)
            {
                WorkingDirectory = steamRoot,
                UseShellExecute = true
            };
            Process.Start(psi);
            _logger.Info("REPAIR", $"Launched Steam ({label}): {args}");
            return new RepairActionResult(true, $"Launched Steam ({label}).", [$"{steamExe} {args}".Trim()]);
        }
        catch (Exception ex)
        {
            return new RepairActionResult(false, $"Failed launching Steam ({ex.Message}).", []);
        }
    }

    /// <summary>
    /// Opens Microsoft's official Visual C++ 2015-2022 Redistributable download page in the default browser.
    /// </summary>
    public RepairActionResult OpenOfficialVcRedistDownload()
    {
        const string x64Url = "https://aka.ms/vs/17/release/vc_redist.x64.exe";
        const string x86Url = "https://aka.ms/vs/17/release/vc_redist.x86.exe";
        try
        {
            Process.Start(new ProcessStartInfo(x64Url) { UseShellExecute = true });
            Process.Start(new ProcessStartInfo(x86Url) { UseShellExecute = true });
            return new RepairActionResult(true, "Opened official Microsoft VC++ x64 & x86 downloads.", [x64Url, x86Url]);
        }
        catch (Exception ex)
        {
            return new RepairActionResult(false, $"Could not open VC++ download links ({ex.Message}).", [x64Url, x86Url]);
        }
    }

    public static int StopAllSteamProcesses()
    {
        var killed = 0;
        foreach (var procName in SteamProcessNames)
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(3000);
                    killed++;
                }
                catch
                {
                    // Ignore inaccessible or already exited processes.
                }
            }
        }
        return killed;
    }

    private DiagnosticCheck CheckCoreClientBinaries(string steamRoot)
    {
        var steamExe = Path.Combine(steamRoot, "steam.exe");
        var exeArch = File.Exists(steamExe) ? ReadPeMachineType(steamExe) : (ushort)0;
        var issues = new List<string>();

        var steamUiPath = Path.Combine(steamRoot, "steamui.dll");
        if (!File.Exists(steamUiPath))
        {
            issues.Add("steamui.dll missing");
        }
        else
        {
            var uiArch = ReadPeMachineType(steamUiPath);
            if (uiArch == 0)
                issues.Add("steamui.dll corrupt/invalid PE");
            else if (exeArch != 0 && uiArch != exeArch)
                issues.Add($"steamui.dll arch mismatch (exe={FormatArch(exeArch)}, dll={FormatArch(uiArch)})");
        }

        foreach (var dll in CoreClientDlls.Where(d => !d.Equals("steamui.dll", StringComparison.OrdinalIgnoreCase)))
        {
            var p = Path.Combine(steamRoot, dll);
            if (!File.Exists(p))
            {
                issues.Add($"{dll} missing");
                continue;
            }
            if (ReadPeMachineType(p) == 0)
                issues.Add($"{dll} invalid PE");
        }

        var steamService = Path.Combine(steamRoot, "bin", "SteamService.exe");
        if (!File.Exists(steamService))
            issues.Add("bin\\SteamService.exe missing");

        return new DiagnosticCheck(
            "Core Client Binaries",
            issues.Count == 0,
            issues.Count == 0
                ? $"steam.exe ({FormatArch(exeArch)}) and core DLLs valid"
                : string.Join(", ", issues.Take(5)),
            issues.Any(i => i.Contains("steamui.dll", StringComparison.OrdinalIgnoreCase))
                ? DiagnosticSeverity.Critical
                : DiagnosticSeverity.Warning);
    }

    private static DiagnosticCheck CheckSystemDllOverrides(string steamRoot)
    {
        var manifest = ReadInstalledManifestRootFiles(steamRoot);
        var found = new List<string>();

        foreach (var name in SystemDllOverrideNames)
        {
            if (manifest.Contains(name))
                continue;

            var path = Path.Combine(steamRoot, name);
            if (!File.Exists(path))
                continue;

            var blocked = false;
            try
            {
                using var fs = File.OpenRead(path);
                _ = fs.ReadByte();
            }
            catch (IOException)
            {
                blocked = true;
            }
            catch (UnauthorizedAccessException)
            {
                blocked = true;
            }

            found.Add(blocked ? $"{name} (blocked/unreadable)" : name);
        }

        return new DiagnosticCheck(
            "System DLL Overrides",
            found.Count == 0,
            found.Count == 0
                ? "No non-Valve system DLL overrides in Steam root"
                : $"Extra DLL(s) blocking Windows files: {string.Join(", ", found)} — click Disable Blocking DLLs",
            DiagnosticSeverity.Critical);
    }

    /// <summary>
    /// Stops Steam (optionally) and disables non-Valve Windows system DLL overrides
    /// (such as dwmapi.dll or xinput1_4.dll) in the Steam folder by renaming them to
    /// *.disabled in place. Leaves hid.dll and official manifest files untouched.
    /// </summary>
    public RepairActionResult DisableSystemDllOverrides(bool stopSteamFirst = true)
    {
        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            return new RepairActionResult(false, "Steam directory not found.", []);

        var details = new List<string>();
        if (stopSteamFirst)
        {
            var stopped = StopAllSteamProcesses();
            if (stopped > 0) details.Add($"Stopped {stopped} running Steam process(es).");
        }

        var count = TryDisableConflictingSystemDllOverrides(steamRoot, details);
        var summary = count > 0
            ? $"Disabled {count} blocking DLL file(s). Open Steam to check if it starts normally."
            : "No blocking third-party DLL overrides were found in your Steam folder.";
        _logger.Info("REPAIR", summary);
        return new RepairActionResult(true, summary, details);
    }

    /// <summary>
    /// Restores any system DLL overrides previously renamed to *.disabled inside the Steam folder,
    /// skipping files where an active DLL already exists.
    /// </summary>
    public RepairActionResult RestoreDisabledSystemDllOverrides()
    {
        var steamRoot = ConfigService.NormalizePath(_config.SteamPath);
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            return new RepairActionResult(false, "Steam directory not found.", []);

        var details = new List<string>();
        var restored = 0;

        foreach (var name in SystemDllOverrideNames)
        {
            var disabledPath = Path.Combine(steamRoot, name + ".disabled");
            var activePath = Path.Combine(steamRoot, name);
            if (!File.Exists(disabledPath))
                continue;

            if (File.Exists(activePath))
            {
                details.Add($"Skipped {name}: active file already exists.");
                continue;
            }

            try
            {
                File.Move(disabledPath, activePath);
                details.Add($"Restored {name}.");
                restored++;
            }
            catch (Exception ex)
            {
                details.Add($"Could not restore {name}: {ex.Message}");
            }
        }

        var summary = restored > 0
            ? $"Restored {restored} disabled DLL file(s)."
            : "No disabled DLL backups found to restore.";
        _logger.Info("REPAIR", summary);
        return new RepairActionResult(true, summary, details);
    }

    /// <summary>
    /// Opens Windows Security Protection History so the user can review blocked or quarantined files.
    /// </summary>
    public RepairActionResult OpenWindowsSecurityThreats()
    {
        if (!OperatingSystem.IsWindows())
            return new RepairActionResult(false, "Windows Security is Windows-only.", []);

        try
        {
            Process.Start(new ProcessStartInfo("windowsdefender://threat/") { UseShellExecute = true });
            return new RepairActionResult(true, "Opened Windows Security Protection History.", ["windowsdefender://threat/"]);
        }
        catch (Exception ex)
        {
            return new RepairActionResult(false, $"Could not open Windows Security ({ex.Message}).", []);
        }
    }

    private static int TryDisableConflictingSystemDllOverrides(string steamRoot, List<string> details)
    {
        var manifest = ReadInstalledManifestRootFiles(steamRoot);
        var disabledCount = 0;

        foreach (var name in SystemDllOverrideNames)
        {
            if (manifest.Contains(name))
                continue;

            var path = Path.Combine(steamRoot, name);
            if (!File.Exists(path))
                continue;

            var target = path + ".disabled";
            if (File.Exists(target))
                target = $"{path}.disabled_{DateTime.Now:yyyyMMddHHmmss}";

            try
            {
                File.Move(path, target);
                details.Add($"Disabled non-Valve override {name} -> {Path.GetFileName(target)} (Windows will load System32\\{name}).");
                disabledCount++;
            }
            catch (Exception ex)
            {
                details.Add($"Could not disable {name}: {ex.Message} (check Windows Security if flagged).");
            }
        }

        return disabledCount;
    }

    private static HashSet<string> ReadInstalledManifestRootFiles(string steamRoot)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var installedPath = Path.Combine(steamRoot, "package", "steam_client_win64.installed");
        if (!File.Exists(installedPath))
            return set;

        try
        {
            foreach (var line in File.ReadLines(installedPath))
            {
                var comma = line.IndexOf(',');
                var entry = (comma >= 0 ? line[..comma] : line).Trim();
                if (entry.Length > 0 && !entry.Contains('\\') && !entry.Contains('/'))
                    set.Add(entry);
            }
        }
        catch
        {
            // Ignore unreadable manifest; fall back to standard override list.
        }

        return set;
    }

    private DiagnosticCheck CheckUpdateStaging(string steamRoot)
    {
        var pkgDir = Path.Combine(steamRoot, "package");
        if (!Directory.Exists(pkgDir))
            return new DiagnosticCheck("Update Staging (package)", true, "package\\ will be created on next Steam update", DiagnosticSeverity.Info);

        var notes = new List<string>();
        if (File.Exists(Path.Combine(pkgDir, "beta")))
            notes.Add("beta opt-in active");
        if (Directory.Exists(Path.Combine(pkgDir, "tmp")))
            notes.Add("stale package\\tmp present");

        var zeroCount = Directory.GetFiles(pkgDir).Count(f => new FileInfo(f).Length == 0);
        if (zeroCount > 0)
            notes.Add($"{zeroCount} zero-byte package file(s)");

        return new DiagnosticCheck(
            "Update Staging (package)",
            notes.Count == 0,
            notes.Count == 0 ? "No stale update staging or zero-byte package files" : string.Join(", ", notes),
            DiagnosticSeverity.Warning);
    }

    private DiagnosticCheck CheckAdditionalConfigs(string steamRoot)
    {
        var bad = new List<string>();
        var loginUsers = Path.Combine(steamRoot, "config", "loginusers.vdf");
        if (File.Exists(loginUsers) && !IsVdfFileValid(loginUsers))
            bad.Add("loginusers.vdf");

        foreach (var lib in _libraryFoldersProvider(steamRoot))
        {
            var steamApps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(steamApps)) continue;
            foreach (var acf in Directory.GetFiles(steamApps, "appmanifest_*.acf"))
            {
                if (!IsVdfFileValid(acf))
                    bad.Add(Path.GetFileName(acf));
            }
        }

        return new DiagnosticCheck(
            "Login & AppManifest Syntax",
            bad.Count == 0,
            bad.Count == 0
                ? "loginusers.vdf and appmanifest_*.acf intact"
                : $"{bad.Count} malformed file(s): {string.Join(", ", bad.Take(4))}",
            DiagnosticSeverity.Critical);
    }

    private DiagnosticCheck CheckDeadLibraryPaths(string steamRoot)
    {
        var vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdfPath))
            return new DiagnosticCheck("Steam Library Folders", true, "Default library only", DiagnosticSeverity.Info);

        var dead = new List<string>();
        try
        {
            var text = File.ReadAllText(vdfPath);
            foreach (Match m in Regex.Matches(text, @"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase))
            {
                var p = m.Groups[1].Value.Replace(@"\\", @"\");
                if (!Directory.Exists(p))
                    dead.Add(p);
            }
        }
        catch
        {
            return new DiagnosticCheck("Steam Library Folders", false, "Could not read libraryfolders.vdf", DiagnosticSeverity.Warning);
        }

        return new DiagnosticCheck(
            "Steam Library Folders",
            dead.Count == 0,
            dead.Count == 0
                ? "All configured library paths exist"
                : $"{dead.Count} missing/disconnected library path(s): {string.Join(", ", dead.Take(2))}",
            DiagnosticSeverity.Warning);
    }

    private DiagnosticCheck CheckDownloadAndTempCaches(string steamRoot)
    {
        var items = 0;
        foreach (var lib in _libraryFoldersProvider(steamRoot))
        {
            items += CountEntries(Path.Combine(lib, "steamapps", "downloading"));
            items += CountEntries(Path.Combine(lib, "steamapps", "temp"));
        }
        var hasBlob = File.Exists(Path.Combine(steamRoot, "ClientRegistry.blob"));

        var parts = new List<string>();
        if (items > 0) parts.Add($"{items} pending downloading/temp entry(s)");
        if (hasBlob) parts.Add("legacy ClientRegistry.blob present");

        return new DiagnosticCheck(
            "Download & Temp Caches",
            parts.Count == 0,
            parts.Count == 0 ? "No leftover download staging files" : string.Join(", ", parts),
            DiagnosticSeverity.Info);
    }

    private static DiagnosticCheck CheckDriveFreeSpace(string steamRoot)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(steamRoot));
            if (string.IsNullOrEmpty(root))
                return new DiagnosticCheck("Drive Free Space", true, "Unavailable", DiagnosticSeverity.Info);

            var di = new DriveInfo(root);
            var freeGb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
            if (freeGb < 0.5)
                return new DiagnosticCheck("Drive Free Space", false, $"{freeGb:F2} GB free on {root} (too low for Steam updates)", DiagnosticSeverity.Critical);
            if (freeGb < 2.0)
                return new DiagnosticCheck("Drive Free Space", false, $"{freeGb:F2} GB free on {root} (low disk space)", DiagnosticSeverity.Warning);

            return new DiagnosticCheck("Drive Free Space", true, $"{freeGb:F1} GB free on {root}", DiagnosticSeverity.Info);
        }
        catch
        {
            return new DiagnosticCheck("Drive Free Space", true, "Could not query drive space", DiagnosticSeverity.Info);
        }
    }

    private static DiagnosticCheck CheckVcRedistRuntimes()
    {
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var sys32 = Path.Combine(winDir, "System32");
        var sysWow = Path.Combine(winDir, "SysWOW64");

        var missing = new List<string>();
        foreach (var dll in new[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll" })
        {
            if (!File.Exists(Path.Combine(sys32, dll)))
                missing.Add($"x64:{dll}");
        }
        foreach (var dll in new[] { "vcruntime140.dll", "msvcp140.dll" })
        {
            if (Directory.Exists(sysWow) && !File.Exists(Path.Combine(sysWow, dll)))
                missing.Add($"x86:{dll}");
        }

        return new DiagnosticCheck(
            "VC++ 2015-2022 Runtimes",
            missing.Count == 0,
            missing.Count == 0
                ? "x64 and x86 VC++ runtime DLLs present"
                : $"Missing: {string.Join(", ", missing)}",
            DiagnosticSeverity.Critical);
    }

    private static DiagnosticCheck CheckSteamClientService()
    {
        try
        {
            var psi = new ProcessStartInfo("sc", "query \"Steam Client Service\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true
            };
            using var proc = Process.Start(psi);
            if (proc is null)
                return new DiagnosticCheck("Steam Client Service", true, "Check skipped", DiagnosticSeverity.Info);
            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);

            if (output.Contains("1060", StringComparison.Ordinal))
                return new DiagnosticCheck("Steam Client Service", false, "Service not installed (run Repair Service)", DiagnosticSeverity.Warning);
            if (output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase))
                return new DiagnosticCheck("Steam Client Service", true, "Installed and running", DiagnosticSeverity.Info);
            return new DiagnosticCheck("Steam Client Service", true, "Installed (stopped/manual — normal when Steam is closed)", DiagnosticSeverity.Info);
        }
        catch
        {
            return new DiagnosticCheck("Steam Client Service", true, "Could not query service state", DiagnosticSeverity.Info);
        }
    }

    private static DiagnosticCheck CheckSteamUrlProtocol(string steamRoot)
    {
        var steamExe = Path.Combine(steamRoot, "steam.exe");
        try
        {
            using var cmdKey = Registry.CurrentUser.OpenSubKey($@"{SteamUrlProtocolSubKey}\shell\open\command")
                               ?? Registry.ClassesRoot.OpenSubKey(@"steam\shell\open\command");
            var val = cmdKey?.GetValue(string.Empty)?.ToString();
            if (string.IsNullOrWhiteSpace(val))
                return new DiagnosticCheck("steam:// URL Protocol", false, "Handler missing (use Fix steam:// Links)", DiagnosticSeverity.Warning);

            var matches = val.Contains(steamExe, StringComparison.OrdinalIgnoreCase);
            return new DiagnosticCheck(
                "steam:// URL Protocol",
                matches,
                matches ? "Points to active steam.exe" : $"Points to different path: {val}",
                DiagnosticSeverity.Warning);
        }
        catch
        {
            return new DiagnosticCheck("steam:// URL Protocol", true, "Could not read protocol key", DiagnosticSeverity.Info);
        }
    }

    private static List<(string Hive, string Value)> FindSteamCompatFlags(string steamRoot)
    {
        var found = new List<(string, string)>();
        if (!OperatingSystem.IsWindows())
            return found;

        void Scan(RegistryKey root, string hiveLabel)
        {
            try
            {
                using var key = root.OpenSubKey(AppCompatLayersSubKey, writable: false);
                if (key is null) return;
                foreach (var name in key.GetValueNames())
                {
                    if (!IsSteamExeRegistryPath(name, steamRoot))
                        continue;
                    var val = key.GetValue(name)?.ToString();
                    if (!string.IsNullOrWhiteSpace(val))
                        found.Add((hiveLabel, val));
                }
            }
            catch
            {
                // Ignore inaccessible registry hives.
            }
        }

        Scan(Registry.CurrentUser, "HKCU");
        Scan(Registry.LocalMachine, "HKLM");
        return found;
    }

    private static bool IsSteamExeRegistryPath(string regValueName, string steamRoot)
    {
        var steamExe = Path.Combine(steamRoot, "steam.exe");
        if (regValueName.Equals(steamExe, StringComparison.OrdinalIgnoreCase))
            return true;
        return regValueName.EndsWith(@"\steam.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> GetRunningSteamProcesses()
    {
        var names = new List<string>();
        foreach (var procName in SteamProcessNames)
        {
            var count = Process.GetProcessesByName(procName).Length;
            if (count > 0)
                names.Add(count > 1 ? $"{procName} ({count})" : procName);
        }
        return names;
    }

    private static bool IsVdfFileValid(string path)
    {
        try
        {
            var content = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(content) || !NonEmptyLineRegex().IsMatch(content))
                return false;

            var depth = 0;
            var inQuotes = false;
            var escaped = false;
            foreach (var ch in content)
            {
                if (escaped) { escaped = false; continue; }
                if (ch == '\\' && inQuotes) { escaped = true; continue; }
                if (ch == '"') { inQuotes = !inQuotes; continue; }
                if (inQuotes) continue;
                if (ch == '{') depth++;
                else if (ch == '}')
                {
                    depth--;
                    if (depth < 0) return false;
                }
            }
            return depth == 0 && !inQuotes;
        }
        catch
        {
            return false;
        }
    }

    private static string FormatArch(ushort peMachine) => peMachine switch
    {
        PeMachineX64 => "x64",
        PeMachineX86 => "x86",
        0 => "invalid",
        _ => $"0x{peMachine:X4}"
    };

    private static int CountEntries(string dir)
    {
        try
        {
            return Directory.Exists(dir) ? Directory.EnumerateFileSystemEntries(dir).Count() : 0;
        }
        catch
        {
            return 0;
        }
    }

    private bool TryBackupAndDeleteFile(string path, string sessionDir, string bucket, List<string> details)
    {
        if (!File.Exists(path)) return false;
        try
        {
            _backups.BackupIfExists(path, sessionDir, bucket);
            File.Delete(path);
            details.Add($"Removed {Path.GetFileName(path)} (backed up).");
            return true;
        }
        catch (Exception ex)
        {
            details.Add($"Could not remove {Path.GetFileName(path)}: {ex.Message}");
            return false;
        }
    }

    private static bool TryDeleteDirectory(string path, List<string> details)
    {
        if (!Directory.Exists(path)) return false;
        try
        {
            Directory.Delete(path, recursive: true);
            details.Add($"Cleared {path}");
            return true;
        }
        catch (Exception ex)
        {
            details.Add($"Partial clear {Path.GetFileName(path)}: {ex.Message}");
            return false;
        }
    }

    private static bool TryClearDirectoryContents(string path, List<string> details)
    {
        if (!Directory.Exists(path)) return false;
        var removedAny = false;
        foreach (var file in Directory.GetFiles(path))
        {
            try { File.Delete(file); removedAny = true; }
            catch (Exception ex) { details.Add($"Skipped {Path.GetFileName(file)}: {ex.Message}"); }
        }
        foreach (var sub in Directory.GetDirectories(path))
        {
            try { Directory.Delete(sub, recursive: true); removedAny = true; }
            catch (Exception ex) { details.Add($"Skipped {Path.GetFileName(sub)}: {ex.Message}"); }
        }
        if (removedAny)
            details.Add($"Cleared contents of {path}");
        return removedAny;
    }
}
