using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Probes artifact availability (lua/manifest) and downloads + validates artifact bundles
/// across ManifestHub, Skyapi, SushiTools, steamtools.site, and local disk cache.
/// </summary>
public sealed partial class ArtifactService
{
    private readonly AppConfig _config;
    private readonly CacheService _cache;
    private readonly ResilientHttpClient _http;
    private readonly AppLogger _logger;
    private readonly string _downloadRoot;

    [GeneratedRegex(@"setManifestid\s*\(\s*(\d+)\s*,\s*[""'](\d+)[""'](?:\s*,\s*\d+)?\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex SetManifestIdRegex();

    [GeneratedRegex(@"href=[""'](https?://[^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlHrefRegex();

    public ArtifactService(
        AppConfig config,
        CacheService cache,
        ResilientHttpClient http,
        AppLogger logger,
        string downloadRoot)
    {
        _config = config;
        _cache = cache;
        _http = http;
        _logger = logger;
        _downloadRoot = downloadRoot;
    }

    public async Task<ArtifactAvailability> ProbeAvailabilityAsync(int appId, CancellationToken ct = default)
    {
        var cachedProbe = _cache.TryGetArtifactProbe(appId, _config.ArtifactProbeCacheTtlMinutes);
        if (cachedProbe is not null)
            return cachedProbe;

        var cachedBundle = _cache.TryLoadCachedArtifacts(appId);
        if (cachedBundle is not null)
        {
            var probeFromCache = new ArtifactAvailability
            {
                AppId = appId,
                HasLua = cachedBundle.Files.Any(f => f.Kind == ArtifactKind.Lua),
                HasManifest = cachedBundle.Files.Any(f => f.Kind == ArtifactKind.Manifest),
                SourceHint = "LocalCache",
                CheckedAtUtc = DateTimeOffset.UtcNow
            };
            _cache.SaveArtifactProbe(probeFromCache);
            return probeFromCache;
        }

        var hasLua = false;
        var hasManifest = false;
        var sourceHint = string.Empty;

        // Probe ManifestHub lua directly (avoids GitHub API rate limits).
        var rawBase = _config.SourceUrls.ManifestHubRawBase.Replace("{appId}", appId.ToString());
        var luaUrl = $"{rawBase.TrimEnd('/')}/{appId}.lua";
        var luaRes = await _http.GetAsync(luaUrl, ct).ConfigureAwait(false);
        if (luaRes.Success && luaRes.Bytes is not null && ArtifactValidator.Validate($"{appId}.lua", luaRes.Bytes).IsValid)
        {
            hasLua = true;
            sourceHint = "ManifestHub";
            var luaText = Encoding.UTF8.GetString(luaRes.Bytes);
            if (SetManifestIdRegex().IsMatch(luaText))
            {
                hasManifest = true;
            }
            else
            {
                // Check ManifestHub tree API to see if manifest blobs sit alongside lua.
                var treeUrl = _config.SourceUrls.ManifestHubTreeApi.Replace("{appId}", appId.ToString());
                var treeRes = await _http.HeadAsync(treeUrl, ct).ConfigureAwait(false);
                if (treeRes.Success)
                    hasManifest = true;
            }
        }
        else
        {
            // Probe fallback zip/lua mirrors via HEAD.
            foreach (var template in _config.SourceUrls.ArtifactZips)
            {
                ct.ThrowIfCancellationRequested();
                var url = template.Replace("{appId}", appId.ToString());
                var head = await _http.HeadAsync(url, ct).ConfigureAwait(false);
                if (head.Success)
                {
                    hasLua = true;
                    hasManifest = url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
                    sourceHint = new Uri(url).Host;
                    break;
                }
            }
        }

        // If offline and we had a stale probe, preserve it rather than overwriting with false.
        if (!hasLua && luaRes.FailureKind == NetworkFailureKind.OfflineOrBlocked)
        {
            var stale = _cache.TryGetArtifactProbe(appId, _config.ArtifactProbeCacheTtlMinutes, allowStale: true);
            if (stale is not null)
                return stale;
        }

        var availability = new ArtifactAvailability
        {
            AppId = appId,
            HasLua = hasLua,
            HasManifest = hasManifest,
            SourceHint = sourceHint,
            CheckedAtUtc = DateTimeOffset.UtcNow
        };
        _cache.SaveArtifactProbe(availability);
        return availability;
    }

    private sealed record SourceFailure(string Source, bool IsNotFound, string Message);

    /// <summary>
    /// Formats a source URL into a readable repository label (e.g. "owner/repo") for logs and UI messages.
    /// </summary>
    public static string FormatSourceLabel(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return url;

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (uri.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase) && segments.Length >= 2)
            return $"{segments[0]}/{segments[1]}";

        if (uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase) &&
            segments.Length >= 3 &&
            segments[0].Equals("repos", StringComparison.OrdinalIgnoreCase))
        {
            return $"{segments[1]}/{segments[2]}";
        }

        return uri.Host;
    }

    public async Task<(ArtifactBundle? Bundle, string? Error)> DownloadBundleAsync(
        int appId,
        IProgress<string>? detailProgress = null,
        CancellationToken ct = default)
    {
        var failures = new List<SourceFailure>();

        // 1. Try ManifestHub (GitHub tree API + raw files, or raw lua + setManifestid).
        var mhLabel = FormatSourceLabel(_config.SourceUrls.ManifestHubRawBase);
        detailProgress?.Report($"Querying {mhLabel}...");
        var mhBundle = await TryDownloadFromManifestHubAsync(appId, detailProgress, failures, ct).ConfigureAwait(false);
        if (mhBundle is not null)
        {
            await FillMissingManifestsFromHubAsync(appId, mhBundle.Files, detailProgress, ct).ConfigureAwait(false);
            PersistDownloadsAndCache(appId, mhBundle.Files);
            return (mhBundle, null);
        }

        // 2. Try configured zip/lua mirrors (e.g. skyflarefox/Skyapi).
        foreach (var template in _config.SourceUrls.ArtifactZips)
        {
            ct.ThrowIfCancellationRequested();
            var url = template.Replace("{appId}", appId.ToString());
            var label = FormatSourceLabel(url);
            detailProgress?.Report($"Trying mirror: {label}...");

            var mirrorBundle = await TryDownloadFromUrlAsync(appId, url, label, failures, ct).ConfigureAwait(false);
            if (mirrorBundle is not null)
            {
                await FillMissingManifestsFromHubAsync(appId, mirrorBundle.Files, detailProgress, ct).ConfigureAwait(false);
                PersistDownloadsAndCache(appId, mirrorBundle.Files);
                return (mirrorBundle, null);
            }
        }

        // 3. Try steamtools.site/download HTML endpoint (only accepts direct valid lua/zip, rejects ad HTML).
        detailProgress?.Report("Trying steamtools.site...");
        var stSiteBundle = await TryDownloadFromSteamToolsSiteAsync(appId, failures, ct).ConfigureAwait(false);
        if (stSiteBundle is not null)
        {
            await FillMissingManifestsFromHubAsync(appId, stSiteBundle.Files, detailProgress, ct).ConfigureAwait(false);
            PersistDownloadsAndCache(appId, stSiteBundle.Files);
            return (stSiteBundle, null);
        }

        // 4. Offline/fallback: use validated local artifact cache if available.
        var cached = _cache.TryLoadCachedArtifacts(appId);
        if (cached is not null)
        {
            _logger.Warn("ARTIFACT", $"Remote sources failed for {appId}; using local artifact cache.");
            detailProgress?.Report("Remote unavailable — loaded validated artifacts from local cache.");
            return (cached, null);
        }

        var checkedSources = failures
            .Select(f => f.Source)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var nonNotFound = failures.Where(f => !f.IsNotFound).ToList();

        string combinedError;
        if (nonNotFound.Count == 0 && checkedSources.Count > 0)
        {
            combinedError =
                $"No Lua or manifest files found for AppID {appId} (checked: {string.Join(", ", checkedSources)}). " +
                "The game may be unreleased, delisted, or not indexed yet.";
        }
        else if (nonNotFound.Count > 0)
        {
            combinedError = string.Join(" | ", nonNotFound.Take(3).Select(f => $"{f.Source}: {f.Message}"));
        }
        else
        {
            combinedError = $"No .lua or .manifest artifacts found for AppID {appId}.";
        }

        _logger.Error("ARTIFACT", $"Failed to fetch artifacts for AppID {appId}: {combinedError}");
        return (null, combinedError);
    }

    private async Task<ArtifactBundle?> TryDownloadFromManifestHubAsync(
        int appId,
        IProgress<string>? detailProgress,
        List<SourceFailure> failures,
        CancellationToken ct)
    {
        var rawBase = _config.SourceUrls.ManifestHubRawBase.Replace("{appId}", appId.ToString()).TrimEnd('/');
        var treeUrl = _config.SourceUrls.ManifestHubTreeApi.Replace("{appId}", appId.ToString());
        var mhLabel = FormatSourceLabel(rawBase);
        var downloaded = new List<ArtifactFile>();

        // 1. Fetch <appId>.lua directly from raw.githubusercontent.com first (avoids 60/hr GitHub REST API rate limit).
        var luaName = $"{appId}.lua";
        var luaUrl = $"{rawBase}/{luaName}";
        detailProgress?.Report($"Downloading {luaName}...");
        var luaRes = await _http.GetAsync(luaUrl, ct).ConfigureAwait(false);
        if (luaRes.Success && luaRes.Bytes is not null)
        {
            var check = ArtifactValidator.Validate(luaName, luaRes.Bytes);
            if (check.IsValid)
            {
                downloaded.Add(new ArtifactFile
                {
                    FileName = luaName,
                    Kind = ArtifactKind.Lua,
                    Content = luaRes.Bytes,
                    SourceUrl = luaUrl,
                    CachedDownloadPath = string.Empty
                });

                // Parse setManifestid(depotId, "manifestId") to fetch manifests via raw URL directly.
                var luaText = Encoding.UTF8.GetString(luaRes.Bytes);
                foreach (Match m in SetManifestIdRegex().Matches(luaText))
                {
                    ct.ThrowIfCancellationRequested();
                    var manifestName = $"{m.Groups[1].Value}_{m.Groups[2].Value}.manifest";
                    var manifestUrl = $"{rawBase}/{manifestName}";
                    detailProgress?.Report($"Downloading {manifestName}...");

                    var mRes = await _http.GetAsync(manifestUrl, ct).ConfigureAwait(false);
                    if (!mRes.Success || mRes.Bytes is null) continue;
                    if (!ArtifactValidator.Validate(manifestName, mRes.Bytes).IsValid) continue;

                    downloaded.Add(new ArtifactFile
                    {
                        FileName = manifestName,
                        Kind = ArtifactKind.Manifest,
                        Content = mRes.Bytes,
                        SourceUrl = manifestUrl,
                        CachedDownloadPath = string.Empty
                    });
                }
            }
            else
            {
                failures.Add(new SourceFailure(mhLabel, IsNotFound: false, check.Reason));
            }
        }
        else if (luaRes.StatusCode != 404)
        {
            failures.Add(new SourceFailure(mhLabel, IsNotFound: false, luaRes.ErrorMessage ?? "Request failed."));
        }

        // 2. Only fall back to GitHub tree API if raw lua wasn't found or had no manifests yet.
        if (downloaded.Count == 0 || !downloaded.Any(f => f.Kind == ArtifactKind.Manifest))
        {
            var treeRes = await _http.GetAsync(treeUrl, ct).ConfigureAwait(false);
            if (treeRes.Success && treeRes.Bytes is not null)
            {
                try
                {
                    using var doc = JsonDocument.Parse(treeRes.Bytes);
                    if (doc.RootElement.TryGetProperty("tree", out var tree) && tree.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var entry in tree.EnumerateArray())
                        {
                            var path = entry.TryGetProperty("path", out var p) ? p.GetString() : null;
                            if (string.IsNullOrWhiteSpace(path)) continue;
                            var fileName = Path.GetFileName(path);
                            if (downloaded.Any(f => f.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase)))
                                continue;
                            var kind = ArtifactValidator.ClassifyExtension(fileName);
                            if (kind is null) continue;

                            var fileUrl = $"{rawBase}/{Uri.EscapeDataString(path)}";
                            detailProgress?.Report($"Downloading {fileName}...");
                            var fRes = await _http.GetAsync(fileUrl, ct).ConfigureAwait(false);
                            if (!fRes.Success || fRes.Bytes is null) continue;
                            if (!ArtifactValidator.Validate(fileName, fRes.Bytes).IsValid) continue;

                            downloaded.Add(new ArtifactFile
                            {
                                FileName = fileName,
                                Kind = kind.Value,
                                Content = fRes.Bytes,
                                SourceUrl = fileUrl,
                                CachedDownloadPath = string.Empty
                            });
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.Warn("ARTIFACT", $"ManifestHub tree JSON parse failed: {ex.Message}");
                }
            }
            else if (downloaded.Count == 0 && luaRes.StatusCode == 404)
            {
                failures.Add(new SourceFailure(mhLabel, IsNotFound: true, "Not found (404)"));
            }
        }

        if (!downloaded.Any(f => f.Kind == ArtifactKind.Lua) && !downloaded.Any(f => f.Kind == ArtifactKind.Manifest))
            return null;

        return new ArtifactBundle
        {
            AppId = appId,
            SourceSummary = $"ManifestHub ({mhLabel})",
            Files = downloaded
        };
    }

    private async Task<ArtifactBundle?> TryDownloadFromUrlAsync(
        int appId,
        string url,
        string sourceLabel,
        List<SourceFailure> failures,
        CancellationToken ct)
    {
        var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!res.Success || res.Bytes is null)
        {
            failures.Add(new SourceFailure(sourceLabel, res.StatusCode == 404, res.ErrorMessage ?? "Request failed."));
            return null;
        }

        if (url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            (res.Bytes.Length >= 2 && res.Bytes[0] == 0x50 && res.Bytes[1] == 0x4B))
        {
            var zipName = $"{appId}.zip";
            var zipCheck = ArtifactValidator.Validate(zipName, res.Bytes);
            if (!zipCheck.IsValid)
            {
                _logger.Warn("VALIDATE", zipCheck.Reason);
                failures.Add(new SourceFailure(sourceLabel, IsNotFound: false, zipCheck.Reason));
                return null;
            }

            var extracted = ExtractValidatedZip(res.Bytes, url);
            if (extracted.Count == 0)
            {
                failures.Add(new SourceFailure(sourceLabel, IsNotFound: false, "ZIP contained no valid artifacts."));
                return null;
            }

            return new ArtifactBundle
            {
                AppId = appId,
                SourceSummary = sourceLabel,
                Files = extracted
            };
        }

        var fileName = Path.GetFileName(new Uri(url).AbsolutePath);
        if (string.IsNullOrWhiteSpace(fileName)) fileName = $"{appId}.lua";

        var check = ArtifactValidator.Validate(fileName, res.Bytes);
        if (!check.IsValid)
        {
            _logger.Warn("VALIDATE", check.Reason);
            failures.Add(new SourceFailure(sourceLabel, IsNotFound: false, check.Reason));
            return null;
        }

        var kind = ArtifactValidator.ClassifyExtension(fileName);
        if (kind is null) return null;

        return new ArtifactBundle
        {
            AppId = appId,
            SourceSummary = sourceLabel,
            Files =
            [
                new ArtifactFile
                {
                    FileName = fileName,
                    Kind = kind.Value,
                    Content = res.Bytes,
                    SourceUrl = url,
                    CachedDownloadPath = string.Empty
                }
            ]
        };
    }

    private async Task<ArtifactBundle?> TryDownloadFromSteamToolsSiteAsync(
        int appId,
        List<SourceFailure> failures,
        CancellationToken ct)
    {
        var postUrl = _config.SourceUrls.SteamToolsSiteDownload;
        var res = await _http.PostFormAsync(postUrl, new Dictionary<string, string>
        {
            ["fileId"] = appId.ToString()
        }, ct).ConfigureAwait(false);

        if (!res.Success || res.Bytes is null)
        {
            failures.Add(new SourceFailure("steamtools.site", res.StatusCode == 404, res.ErrorMessage ?? "Request failed."));
            return null;
        }

        var directErrors = new List<string>();
        // If endpoint returned a direct zip/lua payload, validate it; otherwise inspect href link.
        if (res.Bytes.Length >= 2 && res.Bytes[0] == 0x50 && res.Bytes[1] == 0x4B)
        {
            var direct = await TryExtractDirectPayload(appId, postUrl, res.Bytes, directErrors).ConfigureAwait(false);
            if (direct is null && directErrors.Count > 0)
                failures.Add(new SourceFailure("steamtools.site", IsNotFound: false, directErrors[0]));
            return direct;
        }

        var html = res.AsUtf8String();
        var hrefMatch = HtmlHrefRegex().Match(html);
        if (!hrefMatch.Success)
        {
            failures.Add(new SourceFailure("steamtools.site", IsNotFound: true, "No downloadable link in response."));
            return null;
        }

        var link = hrefMatch.Groups[1].Value;
        var linkRes = await _http.GetAsync(link, ct).ConfigureAwait(false);
        if (!linkRes.Success || linkRes.Bytes is null)
        {
            failures.Add(new SourceFailure("steamtools.site", IsNotFound: true, linkRes.ErrorMessage ?? "Link unavailable."));
            return null;
        }

        // Reject HTML/ad pages cleanly via ArtifactValidator (treat rejected ad/redirect HTML as unavailable).
        var bundle = await TryExtractDirectPayload(appId, link, linkRes.Bytes, directErrors).ConfigureAwait(false);
        if (bundle is null)
            failures.Add(new SourceFailure("steamtools.site", IsNotFound: true, "No direct file available."));
        return bundle;
    }

    private Task<ArtifactBundle?> TryExtractDirectPayload(int appId, string url, byte[] bytes, List<string> errors)
    {
        if (bytes.Length >= 2 && bytes[0] == 0x50 && bytes[1] == 0x4B)
        {
            var zipCheck = ArtifactValidator.Validate($"{appId}.zip", bytes);
            if (!zipCheck.IsValid)
            {
                errors.Add(zipCheck.Reason);
                return Task.FromResult<ArtifactBundle?>(null);
            }

            var files = ExtractValidatedZip(bytes, url);
            return Task.FromResult<ArtifactBundle?>(files.Count > 0
                ? new ArtifactBundle { AppId = appId, SourceSummary = "steamtools.site", Files = files }
                : null);
        }

        var luaCheck = ArtifactValidator.Validate($"{appId}.lua", bytes);
        if (!luaCheck.IsValid)
        {
            errors.Add(luaCheck.Reason);
            return Task.FromResult<ArtifactBundle?>(null);
        }

        return Task.FromResult<ArtifactBundle?>(new ArtifactBundle
        {
            AppId = appId,
            SourceSummary = "steamtools.site",
            Files =
            [
                new ArtifactFile
                {
                    FileName = $"{appId}.lua",
                    Kind = ArtifactKind.Lua,
                    Content = bytes,
                    SourceUrl = url,
                    CachedDownloadPath = string.Empty
                }
            ]
        });
    }

    private List<ArtifactFile> ExtractValidatedZip(byte[] zipBytes, string sourceUrl)
    {
        var files = new List<ArtifactFile>();
        using var ms = new MemoryStream(zipBytes, writable: false);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

        foreach (var entry in archive.Entries)
        {
            if (entry.Length <= 0) continue;
            var name = Path.GetFileName(entry.FullName);
            var kind = ArtifactValidator.ClassifyExtension(name);
            if (kind is null) continue;

            using var es = entry.Open();
            using var outMs = new MemoryStream();
            es.CopyTo(outMs);
            var bytes = outMs.ToArray();

            var check = ArtifactValidator.Validate(name, bytes);
            if (!check.IsValid)
            {
                _logger.Warn("VALIDATE", $"ZIP entry rejected: {check.Reason}");
                continue;
            }

            files.Add(new ArtifactFile
            {
                FileName = name,
                Kind = kind.Value,
                Content = bytes,
                SourceUrl = sourceUrl,
                CachedDownloadPath = string.Empty
            });
        }

        return files;
    }

    private void PersistDownloadsAndCache(int appId, List<ArtifactFile> files)
    {
        var appDownloadDir = Path.Combine(_downloadRoot, appId.ToString());
        try
        {
            Directory.CreateDirectory(appDownloadDir);
            for (var i = 0; i < files.Count; i++)
            {
                var f = files[i];
                var downloadPath = Path.Combine(appDownloadDir, f.FileName);
                File.WriteAllBytes(downloadPath, f.Content);
                _logger.FileWrite(downloadPath, f.Content.Length);
                files[i] = new ArtifactFile
                {
                    FileName = f.FileName,
                    Kind = f.Kind,
                    Content = f.Content,
                    SourceUrl = f.SourceUrl,
                    CachedDownloadPath = downloadPath
                };
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("DOWNLOAD", $"Failed to save raw downloads to {appDownloadDir}: {ex.Message}");
        }

        _cache.SaveArtifactsToCache(appId, files);
        _cache.SaveArtifactProbe(new ArtifactAvailability
        {
            AppId = appId,
            HasLua = files.Any(f => f.Kind == ArtifactKind.Lua),
            HasManifest = files.Any(f => f.Kind == ArtifactKind.Manifest),
            SourceHint = "Cached",
            CheckedAtUtc = DateTimeOffset.UtcNow
        });
    }

    private async Task FillMissingManifestsFromHubAsync(
        int appId,
        List<ArtifactFile> files,
        IProgress<string>? detailProgress,
        CancellationToken ct)
    {
        var luaFile = files.FirstOrDefault(f => f.Kind == ArtifactKind.Lua);
        if (luaFile is null || files.Any(f => f.Kind == ArtifactKind.Manifest))
            return;

        var rawBase = _config.SourceUrls.ManifestHubRawBase.Replace("{appId}", appId.ToString()).TrimEnd('/');
        var luaText = Encoding.UTF8.GetString(luaFile.Content);
        foreach (Match m in SetManifestIdRegex().Matches(luaText))
        {
            ct.ThrowIfCancellationRequested();
            var manifestName = $"{m.Groups[1].Value}_{m.Groups[2].Value}.manifest";
            if (files.Any(f => f.FileName.Equals(manifestName, StringComparison.OrdinalIgnoreCase)))
                continue;

            var manifestUrl = $"{rawBase}/{manifestName}";
            detailProgress?.Report($"Complementing manifest {manifestName} from ManifestHub...");
            var mRes = await _http.GetAsync(manifestUrl, ct).ConfigureAwait(false);
            if (!mRes.Success || mRes.Bytes is null) continue;

            var check = ArtifactValidator.Validate(manifestName, mRes.Bytes);
            if (!check.IsValid) continue;

            files.Add(new ArtifactFile
            {
                FileName = manifestName,
                Kind = ArtifactKind.Manifest,
                Content = mRes.Bytes,
                SourceUrl = manifestUrl,
                CachedDownloadPath = string.Empty
            });
        }
    }
}
