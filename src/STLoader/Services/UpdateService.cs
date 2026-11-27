using System.Reflection;
using System.Text.Json;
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
/// Checks the configured GitHub repository releases when enabled (off by default) or requested manually.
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

        var apiUrl = $"https://api.github.com/repos/{repo}/releases/latest";
        var res = await _http.GetAsync(apiUrl, ct).ConfigureAwait(false);
        if (!res.Success || res.Bytes is null)
        {
            return new UpdateCheckResult(false, false, current, null, null, null,
                $"Update check failed: {res.ErrorMessage}");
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
                    "No release tag found in repository.");
            }

            var cleanLatest = tag.TrimStart('v', 'V');
            var hasNewer = Version.TryParse(cleanLatest, out var latestVer) &&
                           Version.TryParse(current, out var curVer) &&
                           latestVer > curVer;

            var msg = hasNewer
                ? $"Update available: {tag} (current {current})"
                : $"Up to date ({current})";

            _logger.Info("UPDATE", msg);
            return new UpdateCheckResult(true, hasNewer, current, tag, htmlUrl, exeUrl, msg);
        }
        catch (Exception ex)
        {
            _logger.Warn("UPDATE", $"Release JSON parse failed: {ex.Message}");
            return new UpdateCheckResult(false, false, current, null, null, null,
                $"Update parse error: {ex.Message}");
        }
    }
}
