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
    string Message);

/// <summary>
/// Checks the configured GitHub repository releases without hitting the 60/hr unauthenticated
/// GitHub REST API rate limit by reading releases.atom first, with REST API as fallback.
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

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        var current = GetCurrentVersionString();
        var repo = _config.UpdateRepo?.Trim().Trim('/');
        if (string.IsNullOrWhiteSpace(repo) || !repo.Contains('/'))
        {
            return new UpdateCheckResult(false, false, current, null, null, null,
                "Update repository is not configured (expected owner/repo).");
        }

        // 1. Primary: GitHub releases.atom (no 60/hr REST API rate limit).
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
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;
                    if (name is not null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        exeUrl = asset.TryGetProperty("browser_download_url", out var dProp) ? dProp.GetString() : null;
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(tag))
            {
                return new UpdateCheckResult(true, false, current, null, htmlUrl, exeUrl,
                    $"Up to date (v{current}).");
            }

            return BuildComparisonResult(current, tag, htmlUrl, exeUrl);
        }
        catch (Exception ex)
        {
            _logger.Warn("UPDATE", $"Release JSON parse failed: {ex.Message}");
            return new UpdateCheckResult(false, false, current, null, null, null,
                $"Update parse error: {ex.Message}");
        }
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
            return BuildComparisonResult(current, tag, href, assetUrl);
        }
        catch
        {
            return null;
        }
    }

    private UpdateCheckResult BuildComparisonResult(string current, string tag, string? htmlUrl, string? exeUrl)
    {
        var cleanLatest = tag.TrimStart('v', 'V');
        var hasNewer = Version.TryParse(cleanLatest, out var latestVer) &&
                       Version.TryParse(current, out var curVer) &&
                       latestVer > curVer;

        var msg = hasNewer
            ? $"Update available: {tag} (installed: v{current})"
            : $"Up to date (v{current}).";

        _logger.Info("UPDATE", msg);
        return new UpdateCheckResult(true, hasNewer, current, tag, htmlUrl, exeUrl, msg);
    }
}
