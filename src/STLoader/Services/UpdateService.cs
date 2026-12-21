using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using STLoader.Models;

namespace STLoader.Services;

public sealed record UpdateCheckResult(
    bool Succeeded,
    bool UpdateAvailable,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseUrl,
    string? AssetDownloadUrl,
    string Message,
    string? PatchZipDownloadUrl = null);

public sealed record SelfUpdateResult(
    bool Succeeded,
    bool RestartTriggered,
    bool UsedFilePatch,
    string Message);

/// <summary>
/// Checks GitHub releases cleanly via releases.atom, supports hot config/source file sync without restarting,
/// and applies silent in-app updates (preferring small file-only STLoader-patch.zip when unpacked).
/// </summary>
public sealed class UpdateService
{
    private readonly AppConfig _config;
    private readonly ResilientHttpClient _http;
    private readonly AppLogger _logger;

    public UpdateService(AppConfig config, ResilientHttpClient http, AppLogger logger)
    {
        _config = config;
        _http = http;
        _logger = logger;
    }

    public static string GetCurrentVersionString()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v is null ? "1.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    public static bool IsSingleFileBundle(string? appBaseDir = null)
    {
        var dir = string.IsNullOrWhiteSpace(appBaseDir) ? AppContext.BaseDirectory : appBaseDir;
        return !File.Exists(Path.Combine(dir, "STLoader.dll"));
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        var current = GetCurrentVersionString();
        var repo = _config.UpdateRepo?.Trim().Trim('/');
        if (string.IsNullOrWhiteSpace(repo) || !repo.Contains('/'))
        {
            return new UpdateCheckResult(false, false, current, null, null, null,
                "Update repository is not configured (expected owner/repo).");
        }

        // 1. Primary: GitHub releases.atom (avoids 60/hr REST API rate limit).
        var atomUrl = $"https://github.com/{repo}/releases.atom";
        var atomRes = await _http.GetAsync(atomUrl, ct).ConfigureAwait(false);
        if (atomRes.Success && atomRes.Bytes is not null)
        {
            var atomParsed = TryParseAtomFeed(repo, current, atomRes.AsUtf8String());
            if (atomParsed is not null)
            {
                _logger.Info("UPDATE", atomParsed.Message);
                return atomParsed;
            }
        }

        // 2. Fallback: GitHub REST API.
        var apiUrl = $"https://api.github.com/repos/{repo}/releases/latest";
        var res = await _http.GetAsync(apiUrl, ct).ConfigureAwait(false);
        if (!res.Success || res.Bytes is null)
        {
            var reason = res.StatusCode == 403
                ? "GitHub API rate limit reached; try again shortly."
                : res.ErrorMessage ?? "Network unavailable.";
            return new UpdateCheckResult(false, false, current, null, null, null,
                $"Could not check for updates ({reason})");
        }

        try
        {
            using var doc = JsonDocument.Parse(res.Bytes);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
            var htmlUrl = root.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() : null;

            string? exeUrl = null;
            string? patchZipUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;
                    var dl = asset.TryGetProperty("browser_download_url", out var dProp) ? dProp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dl))
                        continue;

                    if (name.EndsWith("STLoader-patch.zip", StringComparison.OrdinalIgnoreCase))
                        patchZipUrl = dl;
                    else if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        exeUrl = dl;
                }
            }

            if (string.IsNullOrWhiteSpace(tag))
            {
                return new UpdateCheckResult(true, false, current, null, htmlUrl, exeUrl,
                    $"Up to date (v{current}).", patchZipUrl);
            }

            return BuildComparisonResult(current, tag, htmlUrl, exeUrl, patchZipUrl);
        }
        catch (Exception ex)
        {
            _logger.Warn("UPDATE", $"Release JSON parse failed: {ex.Message}");
            return new UpdateCheckResult(false, false, current, null, null, null,
                $"Update parse error: {ex.Message}");
        }
    }

    public async Task<(bool Succeeded, string Message)> SyncConfigFilesAsync(ConfigService configSvc, CancellationToken ct = default)
    {
        var repo = _config.UpdateRepo?.Trim().Trim('/');
        if (string.IsNullOrWhiteSpace(repo) || !repo.Contains('/'))
            return (false, "GitHub repository is not set.");

        var rawUrl = $"https://raw.githubusercontent.com/{repo}/main/src/STLoader/config.default.json";
        var res = await _http.GetAsync(rawUrl, ct).ConfigureAwait(false);
        if (!res.Success || res.Bytes is null)
            return (false, $"Could not fetch remote config files ({res.ErrorMessage ?? "offline"}).");

        try
        {
            var latest = JsonSerializer.Deserialize<AppConfig>(res.Bytes, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (latest?.SourceUrls is null)
                return (false, "Remote config.default.json format was unrecognized.");

            _config.SourceUrls = latest.SourceUrls;
            configSvc.Save(_config);
            _logger.Info("UPDATE", "Synced SourceUrls from repository config.default.json.");
            return (true, "Updated source definitions from repository files cleanly (no restart needed).");
        }
        catch (Exception ex)
        {
            return (false, $"Config file sync error: {ex.Message}");
        }
    }

    public async Task<SelfUpdateResult> ApplySilentUpdateAsync(
        UpdateCheckResult check,
        IProgress<string>? statusProgress = null,
        bool launchUpdaterProcess = true,
        string? targetAppDirOverride = null,
        CancellationToken ct = default,
        IProgress<double>? percentProgress = null)
    {
        if (!check.UpdateAvailable)
            return new SelfUpdateResult(false, false, false, "STLoader is already up to date.");

        var appDir = string.IsNullOrWhiteSpace(targetAppDirOverride)
            ? AppContext.BaseDirectory.TrimEnd('\\')
            : Path.GetFullPath(targetAppDirOverride).TrimEnd('\\');
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
            return new SelfUpdateResult(false, false, false, "Could not locate current STLoader executable path.");

        if (!HasDirectoryWriteAccess(appDir))
            return new SelfUpdateResult(false, false, false, "Cannot update in a protected folder without write permission. Move STLoader to a user folder or run as administrator.");

        var isSingleFile = IsSingleFileBundle(appDir);
        var stagingDir = Path.Combine(Path.GetTempPath(), $"STLoader_Upd_{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            // Prefer small file-only STLoader-patch.zip when running in unpacked multi-file mode.
            if (!isSingleFile && !string.IsNullOrWhiteSpace(check.PatchZipDownloadUrl))
            {
                statusProgress?.Report($"Downloading file patch ({check.LatestVersion})...");
                var zipPath = Path.Combine(stagingDir, "STLoader-patch.zip");
                var dlPatch = await _http.DownloadToFileAsync(
                    check.PatchZipDownloadUrl,
                    zipPath,
                    new Progress<(long Down, long? Total)>(p =>
                    {
                        if (p.Total is > 0)
                        {
                            var pct = Math.Clamp(p.Down * 100.0 / p.Total.Value, 0, 100);
                            percentProgress?.Report(pct);
                            statusProgress?.Report($"Downloading file patch {check.LatestVersion}: {pct:F0}%");
                        }
                    }),
                    ct).ConfigureAwait(false);

                if (dlPatch.Succeeded && File.Exists(zipPath) && new FileInfo(zipPath).Length > 64)
                {
                    var payloadDir = Path.Combine(stagingDir, "payload");
                    ZipFile.ExtractToDirectory(zipPath, payloadDir, overwriteFiles: true);
                    percentProgress?.Report(100);

                    if (launchUpdaterProcess)
                    {
                        statusProgress?.Report("Applying file patch and restarting cleanly...");
                        LaunchHiddenSwapper(
                            processId: Environment.ProcessId,
                            targetExePath: exePath,
                            sourceDirOrExe: payloadDir,
                            targetDir: appDir,
                            stagingRoot: stagingDir,
                            isDirectoryCopy: true);
                    }
                    else
                    {
                        if (!string.IsNullOrWhiteSpace(targetAppDirOverride))
                            CopyDirectoryRecursive(payloadDir, appDir);
                        CleanupDirectoryQuietly(stagingDir);
                    }

                    _logger.Info("UPDATE", $"Prepared silent file-only patch for {check.LatestVersion}");
                    return new SelfUpdateResult(true, launchUpdaterProcess, UsedFilePatch: true,
                        $"Applying file-only patch {check.LatestVersion} and restarting...");
                }

                if (ct.IsCancellationRequested)
                {
                    CleanupDirectoryQuietly(stagingDir);
                    return new SelfUpdateResult(false, false, false, "Download cancelled.");
                }
            }

            // Fallback / standalone portable single-file update: silent streamed binary download + hidden swap.
            if (string.IsNullOrWhiteSpace(check.AssetDownloadUrl))
            {
                CleanupDirectoryQuietly(stagingDir);
                return new SelfUpdateResult(false, false, false, "No downloadable release asset URL found.");
            }

            statusProgress?.Report($"Downloading update {check.LatestVersion}...");
            var newExePath = Path.Combine(stagingDir, "STLoader.exe");
            var dlStartTicks = Stopwatch.GetTimestamp();
            var dlExe = await _http.DownloadToFileAsync(
                check.AssetDownloadUrl,
                newExePath,
                new Progress<(long Down, long? Total)>(p =>
                {
                    var mbDone = p.Down / (1024.0 * 1024.0);
                    var elapsedSec = Math.Max(0.25, Stopwatch.GetElapsedTime(dlStartTicks).TotalSeconds);
                    var speedMb = mbDone / elapsedSec;
                    if (p.Total is > 0)
                    {
                        var pct = Math.Clamp(p.Down * 100.0 / p.Total.Value, 0, 100);
                        var mbTotal = p.Total.Value / (1024.0 * 1024.0);
                        percentProgress?.Report(pct);
                        statusProgress?.Report($"Downloading {check.LatestVersion}: {pct:F0}% ({mbDone:F1} / {mbTotal:F1} MB · {speedMb:F1} MB/s)");
                    }
                    else
                    {
                        statusProgress?.Report($"Downloading {check.LatestVersion}: {mbDone:F1} MB ({speedMb:F1} MB/s)...");
                    }
                }),
                ct).ConfigureAwait(false);

            if (!dlExe.Succeeded)
            {
                CleanupDirectoryQuietly(stagingDir);
                return new SelfUpdateResult(false, false, false,
                    dlExe.ErrorMessage ?? "Update download failed.");
            }

            if (!IsValidPeExecutable(newExePath))
            {
                CleanupDirectoryQuietly(stagingDir);
                return new SelfUpdateResult(false, false, false,
                    "Downloaded update file failed executable integrity check.");
            }

            percentProgress?.Report(100);
            if (launchUpdaterProcess)
            {
                statusProgress?.Report("Replacing executable and restarting STLoader...");
                LaunchHiddenSwapper(
                    processId: Environment.ProcessId,
                    targetExePath: exePath,
                    sourceDirOrExe: newExePath,
                    targetDir: appDir,
                    stagingRoot: stagingDir,
                    isDirectoryCopy: false);
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(targetAppDirOverride))
                {
                    Directory.CreateDirectory(appDir);
                    File.Copy(newExePath, Path.Combine(appDir, "STLoader.exe"), overwrite: true);
                }
                CleanupDirectoryQuietly(stagingDir);
            }

            _logger.Info("UPDATE", $"Prepared silent single-file update for {check.LatestVersion}");
            return new SelfUpdateResult(true, launchUpdaterProcess, UsedFilePatch: false,
                $"Downloaded {check.LatestVersion}. Restarting STLoader silently...");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            CleanupDirectoryQuietly(stagingDir);
            return new SelfUpdateResult(false, false, false, "Download cancelled.");
        }
        catch (Exception ex)
        {
            CleanupDirectoryQuietly(stagingDir);
            _logger.Error("UPDATE", $"Silent update failed: {ex.Message}");
            return new SelfUpdateResult(false, false, false, $"Update failed: {ex.Message}");
        }
    }

    private static bool IsValidPeExecutable(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < 100_000)
                return false;
            Span<byte> hdr = stackalloc byte[2];
            using var fs = File.OpenRead(path);
            return fs.Read(hdr) == 2 && hdr[0] == (byte)'M' && hdr[1] == (byte)'Z';
        }
        catch
        {
            return false;
        }
    }

    private static bool HasDirectoryWriteAccess(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".upd_probe_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void CleanupDirectoryQuietly(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // Best-effort staging cleanup.
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var dest = Path.Combine(targetDir, rel);
            var destParent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(destParent))
                Directory.CreateDirectory(destParent);
            File.Copy(file, dest, overwrite: true);
        }
    }

    private static string EscapePsSingleQuoted(string value) => value.Replace("'", "''");

    private static void LaunchHiddenSwapper(
        int processId,
        string targetExePath,
        string sourceDirOrExe,
        string targetDir,
        string stagingRoot,
        bool isDirectoryCopy)
    {
        var scriptPath = Path.Combine(stagingRoot, "apply_update.ps1");
        var srcEsc = EscapePsSingleQuoted(sourceDirOrExe);
        var dstDirEsc = EscapePsSingleQuoted(targetDir);
        var exeEsc = EscapePsSingleQuoted(targetExePath);
        var stageEsc = EscapePsSingleQuoted(stagingRoot);

        var applyAction = isDirectoryCopy
            ? $"Copy-Item -Path '{srcEsc}\\*' -Destination '{dstDirEsc}' -Recurse -Force -ErrorAction Stop"
            : $"Copy-Item -Path '{srcEsc}' -Destination '{exeEsc}' -Force -ErrorAction Stop; Remove-Item -Path '{srcEsc}' -Force -ErrorAction SilentlyContinue";

        var body = $$"""
            try { Wait-Process -Id {{processId}} -Timeout 20 -ErrorAction SilentlyContinue } catch {}
            Start-Sleep -Milliseconds 350
            for ($i = 0; $i -lt 12; $i++) {
                try {
                    {{applyAction}}
                    break
                } catch {
                    Start-Sleep -Milliseconds 300
                }
            }
            Start-Process -FilePath '{{exeEsc}}'
            Remove-Item -Path '{{stageEsc}}' -Recurse -Force -ErrorAction SilentlyContinue
            """;

        File.WriteAllText(scriptPath, body);
        var psi = new ProcessStartInfo("powershell.exe",
            $"-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{scriptPath}\"")
        {
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            UseShellExecute = false
        };
        Process.Start(psi);
    }

    public UpdateCheckResult? TryParseAtomFeed(string repo, string current, string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            XNamespace atom = "http://www.w3.org/2005/Atom";
            var entry = doc.Root?.Element(atom + "entry");
            if (entry is null) return null;

            var href = entry.Element(atom + "link")?.Attribute("href")?.Value;
            if (string.IsNullOrWhiteSpace(href))
            {
                var idVal = entry.Element(atom + "id")?.Value;
                if (!string.IsNullOrWhiteSpace(idVal))
                {
                    var lastSlash = idVal.LastIndexOf('/');
                    if (lastSlash >= 0 && lastSlash < idVal.Length - 1)
                    {
                        var tagFromId = idVal[(lastSlash + 1)..];
                        href = $"https://github.com/{repo}/releases/tag/{tagFromId}";
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(href)) return null;
            var tag = href.TrimEnd('/').Split('/').LastOrDefault();
            if (string.IsNullOrWhiteSpace(tag)) return null;

            var assetUrl = $"https://github.com/{repo}/releases/download/{tag}/STLoader.exe";
            var patchUrl = $"https://github.com/{repo}/releases/download/{tag}/STLoader-patch.zip";
            return BuildComparisonResult(current, tag, href, assetUrl, patchUrl);
        }
        catch
        {
            return null;
        }
    }

    private UpdateCheckResult BuildComparisonResult(string current, string tag, string? htmlUrl, string? exeUrl, string? patchZipUrl = null)
    {
        var cleanLatest = tag.TrimStart('v', 'V');
        var hasNewer = Version.TryParse(cleanLatest, out var latestVer) &&
                       Version.TryParse(current, out var curVer) &&
                       latestVer > curVer;

        var msg = hasNewer
            ? $"Update available: {tag} (installed: v{current})"
            : $"Up to date (v{current}).";

        _logger.Info("UPDATE", msg);
        return new UpdateCheckResult(true, hasNewer, current, tag, htmlUrl, exeUrl, msg, patchZipUrl);
    }
}
