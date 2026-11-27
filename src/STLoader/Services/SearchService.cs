using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using STLoader.Models;

namespace STLoader.Services;

public sealed record SearchOutcome(
    List<GameResult> Results,
    bool FromCacheOnly,
    bool NetworkOffline,
    string StatusMessage);

/// <summary>
/// Debounced game search: local cache first, remote fallback across Steam Store,
/// steamtools.site, and SteamDB HTML parser.
/// </summary>
public sealed partial class SearchService
{
    private readonly AppConfig _config;
    private readonly CacheService _cache;
    private readonly ResilientHttpClient _http;
    private readonly AppLogger _logger;

    [GeneratedRegex(@"<tr[^>]*class=[""'][^""']*\bapp\b[^""']*[""'][^>]*data-appid=[""'](\d+)[""'][^>]*>.*?<a[^>]*href=[""']/app/\d+/[^""']*[""'][^>]*>(.*?)</a>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SteamDbRowRegex();

    [GeneratedRegex(@"<h1[^>]*itemprop=[""']name[""'][^>]*>(.*?)</h1>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SteamDbTitleRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    public SearchService(AppConfig config, CacheService cache, ResilientHttpClient http, AppLogger logger)
    {
        _config = config;
        _cache = cache;
        _http = http;
        _logger = logger;
    }

    public List<GameResult> SearchLocalFirst(string rawQuery, SortMode sortMode = SortMode.Relevance)
    {
        var cleaned = TitleNormalizer.CleanSearchQuery(rawQuery);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            var recent = _cache.GetRecentCatalog(40);
            MarkInstalled(recent);
            return SortResults(recent, sortMode);
        }

        var (cached, _) = _cache.TryGetSearchResults(cleaned, _config.SearchCacheTtlMinutes);
        var catalogMatches = _cache.SearchLocalCatalog(rawQuery, 40);

        var merged = MergeAndRank(rawQuery, (cached ?? []).Concat(catalogMatches), sortMode);
        MarkInstalled(merged);
        return merged;
    }

    public async Task<SearchOutcome> SearchAsync(string rawQuery, SortMode sortMode = SortMode.Relevance, CancellationToken ct = default)
    {
        var cleaned = TitleNormalizer.CleanSearchQuery(rawQuery);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return await BrowseBySortAsync(sortMode, ct).ConfigureAwait(false);
        }

        var (cachedResults, isFresh) = _cache.TryGetSearchResults(cleaned, _config.SearchCacheTtlMinutes);
        var catalogMatches = _cache.SearchLocalCatalog(rawQuery, 40);

        if (isFresh && cachedResults is { Count: > 0 })
        {
            var localMerged = MergeAndRank(rawQuery, cachedResults.Concat(catalogMatches), sortMode);
            MarkInstalled(localMerged);
            _logger.Info("SEARCH", $"Cache hit for '{cleaned}' ({localMerged.Count} results)");
            return new SearchOutcome(localMerged, FromCacheOnly: true, NetworkOffline: false,
                $"Cached results ({localMerged.Count})");
        }

        var exactAppId = TitleNormalizer.TryExtractAppId(rawQuery);
        var tasks = new List<Task<SourceSearchResult>>
        {
            SearchSteamStoreAsync(cleaned, ct),
            SearchSteamToolsSiteAsync(cleaned, ct),
            SearchSteamDbHtmlAsync(cleaned, ct)
        };

        if (exactAppId.HasValue)
        {
            tasks.Add(FetchSteamAppDetailsAsync(exactAppId.Value, ct));
            tasks.Add(FetchSteamDbAppHtmlAsync(exactAppId.Value, ct));
        }

        var outcomes = await Task.WhenAll(tasks).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var remoteItems = outcomes.SelectMany(o => o.Items).ToList();
        var anySourceSucceeded = outcomes.Any(o => o.Succeeded);
        var allOffline = outcomes.All(o => o.OfflineOrBlocked);

        if (remoteItems.Count > 0)
        {
            var merged = MergeAndRank(rawQuery, remoteItems.Concat(catalogMatches), sortMode);
            MarkInstalled(merged);
            _cache.SaveSearchResults(cleaned, merged);
            _logger.Info("SEARCH", $"Remote search for '{cleaned}' returned {merged.Count} results");
            return new SearchOutcome(merged, FromCacheOnly: false, NetworkOffline: false,
                $"Found {merged.Count} results");
        }

        // Fall back to stale cache or local catalog if remote failed or returned nothing.
        var fallback = MergeAndRank(rawQuery, (cachedResults ?? []).Concat(catalogMatches), sortMode);
        MarkInstalled(fallback);

        if (!anySourceSucceeded)
        {
            var firstErr = outcomes.FirstOrDefault(o => !string.IsNullOrWhiteSpace(o.Error))?.Error
                ?? "All remote sources unreachable";
            var msg = fallback.Count > 0
                ? $"Network unavailable ({firstErr}) — showing {fallback.Count} cached results"
                : $"Network unavailable ({firstErr}) — no cached match for '{cleaned}'";
            _logger.Warn("SEARCH", msg);
            return new SearchOutcome(fallback, FromCacheOnly: true, NetworkOffline: allOffline || !anySourceSucceeded, msg);
        }

        return new SearchOutcome(fallback, FromCacheOnly: false, NetworkOffline: false,
            fallback.Count > 0 ? $"Found {fallback.Count} cached results" : $"No matches for '{cleaned}'");
    }

    public async Task<SearchOutcome> BrowseBySortAsync(SortMode sortMode, CancellationToken ct = default)
    {
        var cached = _cache.GetRecentCatalog(40);
        if (sortMode == SortMode.Relevance && cached.Count > 0)
        {
            MarkInstalled(cached);
            return new SearchOutcome(cached, FromCacheOnly: true, NetworkOffline: false,
                $"Showing {cached.Count} cached games");
        }

        var url = _config.SourceUrls.SteamFeaturedCategories;
        var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (res.Success && res.Bytes is not null)
        {
            var parsed = ParseFeaturedCategories(res.Bytes, sortMode);
            if (parsed.Count > 0)
            {
                _cache.UpsertCatalog(parsed);
                var sorted = SortResults(parsed, sortMode);
                MarkInstalled(sorted);
                return new SearchOutcome(sorted, FromCacheOnly: false, NetworkOffline: false,
                    $"Showing {sorted.Count} {sortMode.ToString().ToLowerInvariant()} titles");
            }
        }

        MarkInstalled(cached);
        var offline = !res.Success && res.FailureKind == NetworkFailureKind.OfflineOrBlocked;
        var fallbackSorted = SortResults(cached, sortMode);
        var msg = fallbackSorted.Count > 0
            ? (offline ? $"Network unavailable — showing {fallbackSorted.Count} cached games" : $"Showing {fallbackSorted.Count} cached games")
            : "Type a game name or Steam AppID to search.";
        return new SearchOutcome(fallbackSorted, FromCacheOnly: true, NetworkOffline: offline, msg);
    }

    public List<GameResult> GetLoadedSteamApps()
    {
        var stPluginDir = ConfigService.GetStPluginDir(_config.SteamPath);
        if (!System.IO.Directory.Exists(stPluginDir))
            return [];

        var results = new List<GameResult>();
        foreach (var file in System.IO.Directory.GetFiles(stPluginDir, "*.lua"))
        {
            var stem = System.IO.Path.GetFileNameWithoutExtension(file);
            if (!int.TryParse(stem, out var appId) || appId <= 0)
                continue;

            var catalogMatch = _cache.TryFindInCatalog(appId);
            var item = catalogMatch is not null
                ? new GameResult
                {
                    AppId = catalogMatch.AppId,
                    Title = catalogMatch.Title,
                    NormalizedTitle = catalogMatch.NormalizedTitle,
                    PosterUrl = catalogMatch.PosterUrl,
                    FallbackPosterUrl = catalogMatch.FallbackPosterUrl,
                    HasLua = true,
                    HasManifest = catalogMatch.HasManifest,
                    IsInstalledInSteam = true,
                    Sources = ["stplug-in", .. catalogMatch.Sources],
                    CachedAtUtc = new DateTimeOffset(System.IO.File.GetLastWriteTimeUtc(file), TimeSpan.Zero)
                }
                : CreateGameResult(appId, $"AppID {appId}", "stplug-in");

            item.HasLua = true;
            item.IsInstalledInSteam = true;
            results.Add(item);
        }

        return results.OrderByDescending(r => r.CachedAtUtc).ToList();
    }

    public List<GameResult> SortResults(IEnumerable<GameResult> items, SortMode sortMode)
    {
        var list = items.ToList();
        return sortMode switch
        {
            SortMode.Top => list
                .OrderByDescending(r => r.RecommendationsCount)
                .ThenByDescending(r => r.MetacriticScore)
                .ThenBy(r => r.PopularityRank > 0 ? r.PopularityRank : int.MaxValue)
                .ThenByDescending(r => r.MatchScore)
                .ThenBy(r => r.AppId)
                .ToList(),
            SortMode.Newest => list
                .OrderByDescending(r => r.ReleaseDateUtc ?? DateTimeOffset.MinValue)
                .ThenByDescending(r => r.AppId)
                .ToList(),
            SortMode.Random => ShuffleCopy(list),
            _ => list
                .OrderBy(r => (int)r.MatchKind)
                .ThenByDescending(r => r.MatchScore)
                .ThenBy(r => r.AppId)
                .ToList()
        };
    }

    private static List<GameResult> ShuffleCopy(List<GameResult> list)
    {
        var copy = new List<GameResult>(list);
        for (var i = copy.Count - 1; i > 0; i--)
        {
            var j = Random.Shared.Next(i + 1);
            (copy[i], copy[j]) = (copy[j], copy[i]);
        }
        return copy;
    }

    private List<GameResult> ParseFeaturedCategories(byte[] jsonBytes, SortMode sortMode)
    {
        var list = new List<GameResult>();
        try
        {
            using var doc = JsonDocument.Parse(jsonBytes);
            string[] buckets = sortMode == SortMode.Newest
                ? ["new_releases", "coming_soon", "top_sellers"]
                : ["top_sellers", "specials", "new_releases"];

            var rank = 1;
            foreach (var bucket in buckets)
            {
                if (!doc.RootElement.TryGetProperty(bucket, out var node) ||
                    !node.TryGetProperty("items", out var items) ||
                    items.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var item in items.EnumerateArray())
                {
                    if (!item.TryGetProperty("id", out var idProp) || !idProp.TryGetInt32(out var appId) || appId <= 0)
                        continue;

                    var name = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    var gr = CreateGameResult(appId, name, $"Steam:{bucket}");
                    gr.PopularityRank = rank++;
                    list.Add(gr);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("SEARCH", $"Featured categories parse failed: {ex.Message}");
        }

        return list.DistinctBy(g => g.AppId).Take(40).ToList();
    }

    private async Task<SourceSearchResult> SearchSteamStoreAsync(string query, CancellationToken ct)
    {
        var url = _config.SourceUrls.SteamStoreSearch.Replace("{query}", Uri.EscapeDataString(query));
        var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!res.Success || res.Bytes is null)
            return SourceSearchResult.Fail(res.FailureKind == NetworkFailureKind.OfflineOrBlocked, res.ErrorMessage);

        try
        {
            using var doc = JsonDocument.Parse(res.Bytes);
            var list = new List<GameResult>();
            var rank = 1;
            if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    if (!item.TryGetProperty("id", out var idProp) || !idProp.TryGetInt32(out var appId))
                        continue;

                    var name = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    var gr = CreateGameResult(appId, name, "SteamStore");
                    gr.PopularityRank = rank++;
                    if (item.TryGetProperty("tiny_image", out var tinyProp))
                        gr.StoreTinyImageUrl = tinyProp.GetString();
                    list.Add(gr);
                }
            }
            return SourceSearchResult.Ok(list);
        }
        catch (Exception ex)
        {
            _logger.Warn("SEARCH", $"SteamStore JSON parse error: {ex.Message}");
            return SourceSearchResult.Fail(false, "SteamStore parse error");
        }
    }

    private async Task<SourceSearchResult> SearchSteamToolsSiteAsync(string query, CancellationToken ct)
    {
        var url = _config.SourceUrls.SteamToolsSiteSearch.Replace("{query}", Uri.EscapeDataString(query));
        var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!res.Success || res.Bytes is null)
            return SourceSearchResult.Fail(res.FailureKind == NetworkFailureKind.OfflineOrBlocked, res.ErrorMessage);

        try
        {
            using var doc = JsonDocument.Parse(res.Bytes);
            var list = new List<GameResult>();
            if (doc.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in results.EnumerateArray())
                {
                    if (!item.TryGetProperty("id", out var idProp) || !idProp.TryGetInt32(out var appId))
                        continue;

                    var name = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    var gr = CreateGameResult(appId, name, "steamtools.site");
                    if (item.TryGetProperty("image", out var imgProp))
                        gr.StoreTinyImageUrl = imgProp.GetString();
                    list.Add(gr);
                }
            }
            return SourceSearchResult.Ok(list);
        }
        catch (Exception ex)
        {
            _logger.Warn("SEARCH", $"steamtools.site parse error: {ex.Message}");
            return SourceSearchResult.Fail(false, "steamtools.site parse error");
        }
    }

    private async Task<SourceSearchResult> SearchSteamDbHtmlAsync(string query, CancellationToken ct)
    {
        var url = _config.SourceUrls.SteamDbSearch.Replace("{query}", Uri.EscapeDataString(query));
        var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!res.Success || res.Bytes is null)
            return SourceSearchResult.Fail(res.FailureKind == NetworkFailureKind.OfflineOrBlocked, res.ErrorMessage);

        var list = ParseSteamDbSearchHtml(res.AsUtf8String());
        return SourceSearchResult.Ok(list);
    }

    public List<GameResult> ParseSteamDbSearchHtml(string html)
    {
        var list = new List<GameResult>();
        if (string.IsNullOrWhiteSpace(html)) return list;

        foreach (Match m in SteamDbRowRegex().Matches(html))
        {
            if (!int.TryParse(m.Groups[1].Value, out var appId) || appId <= 0)
                continue;

            var rawTitle = HtmlTagRegex().Replace(m.Groups[2].Value, string.Empty);
            var title = WebUtility.HtmlDecode(rawTitle).Trim();
            if (string.IsNullOrWhiteSpace(title)) continue;

            list.Add(CreateGameResult(appId, title, "SteamDB"));
        }
        return list;
    }

    private async Task<SourceSearchResult> FetchSteamAppDetailsAsync(int appId, CancellationToken ct)
    {
        var url = _config.SourceUrls.SteamAppDetails.Replace("{appId}", appId.ToString());
        var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!res.Success || res.Bytes is null)
            return SourceSearchResult.Fail(res.FailureKind == NetworkFailureKind.OfflineOrBlocked, res.ErrorMessage);

        try
        {
            using var doc = JsonDocument.Parse(res.Bytes);
            if (doc.RootElement.TryGetProperty(appId.ToString(), out var appNode) &&
                appNode.TryGetProperty("success", out var okProp) && okProp.GetBoolean() &&
                appNode.TryGetProperty("data", out var dataNode) &&
                dataNode.TryGetProperty("name", out var nameProp))
            {
                var name = nameProp.GetString();
                if (!string.IsNullOrWhiteSpace(name))
                    return SourceSearchResult.Ok([CreateGameResult(appId, name, "SteamAppDetails")]);
            }
            return SourceSearchResult.Ok([]);
        }
        catch
        {
            return SourceSearchResult.Fail(false, "AppDetails parse error");
        }
    }

    private async Task<SourceSearchResult> FetchSteamDbAppHtmlAsync(int appId, CancellationToken ct)
    {
        var url = _config.SourceUrls.SteamDbApp.Replace("{appId}", appId.ToString());
        var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!res.Success || res.Bytes is null)
            return SourceSearchResult.Fail(res.FailureKind == NetworkFailureKind.OfflineOrBlocked, res.ErrorMessage);

        var html = res.AsUtf8String();
        var match = SteamDbTitleRegex().Match(html);
        if (!match.Success) return SourceSearchResult.Ok([]);

        var title = WebUtility.HtmlDecode(HtmlTagRegex().Replace(match.Groups[1].Value, string.Empty)).Trim();
        return string.IsNullOrWhiteSpace(title)
            ? SourceSearchResult.Ok([])
            : SourceSearchResult.Ok([CreateGameResult(appId, title, "SteamDB")]);
    }

    private GameResult CreateGameResult(int appId, string title, string source) => new()
    {
        AppId = appId,
        Title = title.Trim(),
        NormalizedTitle = TitleNormalizer.NormalizeTitle(title),
        PosterUrl = _config.SourceUrls.PosterPrimary.Replace("{appId}", appId.ToString()),
        FallbackPosterUrl = _config.SourceUrls.PosterFallback.Replace("{appId}", appId.ToString()),
        Sources = [source],
        CachedAtUtc = DateTimeOffset.UtcNow
    };

    private List<GameResult> MergeAndRank(string rawQuery, IEnumerable<GameResult> items, SortMode sortMode = SortMode.Relevance)
    {
        var map = new Dictionary<int, GameResult>();
        foreach (var item in items)
        {
            if (item.AppId <= 0 || string.IsNullOrWhiteSpace(item.Title))
                continue;

            if (map.TryGetValue(item.AppId, out var existing))
            {
                foreach (var src in item.Sources)
                {
                    if (!existing.Sources.Contains(src, StringComparer.OrdinalIgnoreCase))
                        existing.Sources.Add(src);
                }
                if (item.HasLua.HasValue && !existing.HasLua.HasValue) existing.HasLua = item.HasLua;
                if (item.HasManifest.HasValue && !existing.HasManifest.HasValue) existing.HasManifest = item.HasManifest;
                if (item.RecommendationsCount > existing.RecommendationsCount) existing.RecommendationsCount = item.RecommendationsCount;
                if (item.MetacriticScore > existing.MetacriticScore) existing.MetacriticScore = item.MetacriticScore;
                if (item.ReleaseDateUtc.HasValue && !existing.ReleaseDateUtc.HasValue) existing.ReleaseDateUtc = item.ReleaseDateUtc;
                if (item.PopularityRank > 0 && (existing.PopularityRank == 0 || item.PopularityRank < existing.PopularityRank))
                    existing.PopularityRank = item.PopularityRank;
                if (string.IsNullOrWhiteSpace(existing.StoreTinyImageUrl) && !string.IsNullOrWhiteSpace(item.StoreTinyImageUrl))
                    existing.StoreTinyImageUrl = item.StoreTinyImageUrl;
                if (string.IsNullOrWhiteSpace(existing.HeaderImageUrl) && !string.IsNullOrWhiteSpace(item.HeaderImageUrl))
                    existing.HeaderImageUrl = item.HeaderImageUrl;
            }
            else
            {
                var (kind, score) = TitleNormalizer.ScoreMatch(rawQuery, item.AppId, item.Title);
                item.MatchKind = kind;
                item.MatchScore = score;
                map[item.AppId] = item;
            }
        }

        return SortResults(map.Values, sortMode).Take(60).ToList();
    }

    private void MarkInstalled(IEnumerable<GameResult> results)
    {
        foreach (var r in results)
        {
            r.IsInstalledInSteam = ConfigService.IsAppInstalledInSteam(_config.SteamPath, r.AppId);
        }
    }

    private sealed record SourceSearchResult(bool Succeeded, bool OfflineOrBlocked, List<GameResult> Items, string? Error)
    {
        public static SourceSearchResult Ok(List<GameResult> items) => new(true, false, items, null);
        public static SourceSearchResult Fail(bool offline, string? error) => new(false, offline, [], error);
    }
}
