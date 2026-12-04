using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using STLoader.Models;

namespace STLoader.Services;

public sealed record SearchOutcome(
    List<GameResult> Results,
    bool FromCacheOnly,
    bool NetworkOffline,
    string StatusMessage,
    int FilteredNsfwCount = 0,
    bool QueryLooksNsfw = false,
    bool HasMore = false);

/// <summary>
/// Debounced game search: local cache first, remote fallback across Steam Store,
/// steamtools.site, SteamDB HTML parser, category browsing, and NSFW filtering.
/// </summary>
public sealed partial class SearchService
{
    private readonly AppConfig _config;
    private readonly CacheService _cache;
    private readonly ResilientHttpClient _http;
    private readonly AppLogger _logger;
    private readonly MetadataService? _metadata;

    [GeneratedRegex(@"<tr[^>]*class=[""'][^""']*\bapp\b[^""']*[""'][^>]*data-appid=[""'](\d+)[""'][^>]*>.*?<a[^>]*href=[""']/app/\d+/[^""']*[""'][^>]*>(.*?)</a>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SteamDbRowRegex();

    [GeneratedRegex(@"<h1[^>]*itemprop=[""']name[""'][^>]*>(.*?)</h1>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SteamDbTitleRegex();

    [GeneratedRegex(@"/apps/(\d+)/", RegexOptions.IgnoreCase)]
    private static partial Regex AppIdInLogoRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    public SearchService(
        AppConfig config,
        CacheService cache,
        ResilientHttpClient http,
        AppLogger logger,
        MetadataService? metadata = null)
    {
        _config = config;
        _cache = cache;
        _http = http;
        _logger = logger;
        _metadata = metadata;
    }

    public static IReadOnlyList<CategoryDefinition> GetCuratedCategories() =>
    [
        new CategoryDefinition { TagId = 19, Name = "Action", PreviewAppId = 814380, Description = "Fast-paced combat, reflex challenges, melee brawlers, and shooters." },
        new CategoryDefinition { TagId = 122, Name = "RPG", PreviewAppId = 1245620, Description = "Character progression, quests, skill trees, and story-rich worlds." },
        new CategoryDefinition { TagId = 9, Name = "Strategy", PreviewAppId = 289070, Description = "Tactical planning, grand 4X empires, RTS battles, and resource management." },
        new CategoryDefinition { TagId = 599, Name = "Simulation", PreviewAppId = 227300, Description = "Authentic physics, city builders, life sims, and vehicle simulators." },
        new CategoryDefinition { TagId = 21, Name = "Adventure", PreviewAppId = 1174180, Description = "Exploration, environmental puzzles, and narrative-focused journeys." },
        new CategoryDefinition { TagId = 492, Name = "Indie", PreviewAppId = 367520, Description = "Creative, handcrafted, and experimental titles from independent studios." },
        new CategoryDefinition { TagId = 699, Name = "Racing", PreviewAppId = 1551360, Description = "Arcade motorsport, open-world driving, drifting, and track competitions." },
        new CategoryDefinition { TagId = 1667, Name = "Horror", PreviewAppId = 2050650, Description = "Atmospheric tension, psychological dread, and survival horror." },
        new CategoryDefinition { TagId = 3859, Name = "Multiplayer", PreviewAppId = 553850, Description = "Online PvP, competitive arenas, and squad-based co-op experiences." },
        new CategoryDefinition { TagId = 1685, Name = "Co-op", PreviewAppId = 1426210, Description = "Online and local co-operative campaigns built for playing together." },
        new CategoryDefinition { TagId = 1663, Name = "FPS & Shooter", PreviewAppId = 782330, Description = "First-person and tactical shooters with high-impact gunplay." },
        new CategoryDefinition { TagId = 1695, Name = "Open World", PreviewAppId = 1091500, Description = "Vast non-linear sandboxes built for seamless exploration." },
        new CategoryDefinition { TagId = 1662, Name = "Survival", PreviewAppId = 892970, Description = "Scavenging, base building, crafting, and enduring hostile worlds." },
        new CategoryDefinition { TagId = 4182, Name = "Singleplayer", PreviewAppId = 292030, Description = "Curated solo campaigns crafted for uninterrupted one-player immersion." },
        new CategoryDefinition { TagId = 1716, Name = "Roguelike", PreviewAppId = 1145360, Description = "Procedural runs, permadeath stakes, and replayable build synergies." },
        new CategoryDefinition { TagId = 4085, Name = "Anime", PreviewAppId = 1687950, Description = "Stylized JRPGs, visual adventures, and Japanese anime aesthetics." },
        new CategoryDefinition { TagId = 1664, Name = "Puzzle", PreviewAppId = 620, Description = "Brain-teasing logic chambers, spatial mechanics, and mysteries." },
        new CategoryDefinition { TagId = 3942, Name = "Sci-Fi", PreviewAppId = 1328670, Description = "Space operas, cyberpunk futures, and futuristic worlds." },
        new CategoryDefinition { TagId = 1625, Name = "Platformer", PreviewAppId = 504230, Description = "Precision jumping, side-scrolling worlds, and movement challenges." },
        new CategoryDefinition { TagId = 1743, Name = "Fighting", PreviewAppId = 1364780, Description = "Competitive 1v1 fighters, martial arts arenas, and combo mastery." },
        new CategoryDefinition { TagId = 3810, Name = "Sandbox", PreviewAppId = 105600, Description = "Open-ended creativity, building tools, and player-driven worlds." },
        new CategoryDefinition { TagId = 701, Name = "Sports", PreviewAppId = 252950, Description = "Competitive athletics, stadium matches, and arcade sports." },
        new CategoryDefinition { TagId = 12095, Name = "NSFW / Adult Only", PreviewAppId = 0, IsNsfwCategory = true, Description = "18+ mature sexual content titles (requires NSFW setting enabled)." },
        new CategoryDefinition { TagId = 9130, Name = "Hentai / Adult Anime", PreviewAppId = 0, IsNsfwCategory = true, Description = "18+ adult anime and visual novel titles (requires NSFW setting enabled)." },
        new CategoryDefinition { TagId = 6650, Name = "Nudity & Mature", PreviewAppId = 0, IsNsfwCategory = true, Description = "Mature themes with explicit nudity (requires NSFW setting enabled)." }
    ];

    public List<GameResult> SearchLocalFirst(string rawQuery, SortMode sortMode = SortMode.Relevance)
    {
        var cleaned = TitleNormalizer.CleanSearchQuery(rawQuery);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            var recent = _cache.GetRecentCatalog(36);
            MarkInstalled(recent);
            var (filteredRecent, _) = ApplyNsfwFilter(recent);
            return SortResults(filteredRecent, sortMode);
        }

        var (cached, _) = _cache.TryGetSearchResults(cleaned, _config.SearchCacheTtlMinutes);
        var catalogMatches = _cache.SearchLocalCatalog(rawQuery, 36);

        var merged = MergeAndRank(rawQuery, (cached ?? []).Concat(catalogMatches), sortMode);
        MarkInstalled(merged);
        var (filtered, _) = ApplyNsfwFilter(merged);
        return filtered;
    }

    public async Task<SearchOutcome> SearchAsync(string rawQuery, SortMode sortMode = SortMode.Relevance, CancellationToken ct = default)
    {
        var cleaned = TitleNormalizer.CleanSearchQuery(rawQuery);
        var queryNsfw = NsfwFilterService.IsQueryExplicitlyNsfw(rawQuery);

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return await BrowseBySortAsync(sortMode, ct).ConfigureAwait(false);
        }

        var (cachedResults, isFresh) = _cache.TryGetSearchResults(cleaned, _config.SearchCacheTtlMinutes);
        var catalogMatches = _cache.SearchLocalCatalog(rawQuery, 36);

        if (isFresh && cachedResults is { Count: > 0 })
        {
            var localMerged = MergeAndRank(rawQuery, cachedResults.Concat(catalogMatches), sortMode);
            MarkInstalled(localMerged);
            await CheckNsfwMetadataAsync(localMerged, ct).ConfigureAwait(false);
            var (visibleCached, nsfwCachedCount) = ApplyNsfwFilter(localMerged);
            _logger.Info("SEARCH", $"Cache hit for '{cleaned}' ({visibleCached.Count} visible, {nsfwCachedCount} nsfw filtered)");
            return new SearchOutcome(visibleCached, FromCacheOnly: true, NetworkOffline: false,
                $"Cached results ({visibleCached.Count})", nsfwCachedCount, queryNsfw);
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
            await CheckNsfwMetadataAsync(merged, ct).ConfigureAwait(false);
            _cache.SaveSearchResults(cleaned, merged);
            var (visible, nsfwCount) = ApplyNsfwFilter(merged);
            _logger.Info("SEARCH", $"Remote search for '{cleaned}' returned {visible.Count} visible ({nsfwCount} nsfw filtered)");
            return new SearchOutcome(visible, FromCacheOnly: false, NetworkOffline: false,
                $"Found {visible.Count} results", nsfwCount, queryNsfw);
        }

        var fallback = MergeAndRank(rawQuery, (cachedResults ?? []).Concat(catalogMatches), sortMode);
        MarkInstalled(fallback);
        await CheckNsfwMetadataAsync(fallback, ct).ConfigureAwait(false);
        var (visibleFallback, fallbackNsfw) = ApplyNsfwFilter(fallback);

        if (!anySourceSucceeded)
        {
            var firstErr = outcomes.FirstOrDefault(o => !string.IsNullOrWhiteSpace(o.Error))?.Error
                ?? "All remote sources unreachable";
            var msg = visibleFallback.Count > 0
                ? $"Network unavailable ({firstErr}) — showing {visibleFallback.Count} cached results"
                : $"Network unavailable ({firstErr}) — no cached match for '{cleaned}'";
            _logger.Warn("SEARCH", msg);
            return new SearchOutcome(visibleFallback, FromCacheOnly: true, NetworkOffline: allOffline || !anySourceSucceeded,
                msg, fallbackNsfw, queryNsfw);
        }

        return new SearchOutcome(visibleFallback, FromCacheOnly: false, NetworkOffline: false,
            visibleFallback.Count > 0 ? $"Found {visibleFallback.Count} cached results" : $"No matches for '{cleaned}'",
            fallbackNsfw, queryNsfw);
    }

    public Task<SearchOutcome> SearchByCategoryAsync(CategoryDefinition category, SortMode sortMode = SortMode.Relevance, CancellationToken ct = default) =>
        SearchByCategoryAsync(category, sortMode, startOffset: 0, pageSize: 24, ct);

    public async Task<SearchOutcome> SearchByCategoryAsync(
        CategoryDefinition category,
        SortMode sortMode,
        int startOffset,
        int pageSize = 24,
        CancellationToken ct = default)
    {
        if (category.IsNsfwCategory)
        {
            if (!_config.ShowNsfwContent)
            {
                return new SearchOutcome(
                    [],
                    FromCacheOnly: false,
                    NetworkOffline: false,
                    $"Category '{category.Name}' contains 18+ NSFW games and is currently hidden.",
                    FilteredNsfwCount: 1,
                    QueryLooksNsfw: true,
                    HasMore: false);
            }

            return await SearchNsfwCategoryAsync(category, sortMode, startOffset, pageSize, ct).ConfigureAwait(false);
        }

        pageSize = Math.Clamp(pageSize, 12, 48);
        var cacheKey = $"__cat_{category.TagId}_{startOffset}_{pageSize}_{(int)sortMode}_v2";
        var (cached, isFresh) = startOffset == 0 && sortMode != SortMode.Random
            ? _cache.TryGetSearchResults(cacheKey, _config.SearchCacheTtlMinutes)
            : (null, false);

        if (isFresh && cached is { Count: > 0 })
        {
            MarkInstalled(cached);
            await CheckNsfwMetadataAsync(cached, ct).ConfigureAwait(false);
            var (visibleCached, nsfwCached) = ApplyNsfwFilter(cached);
            var sortedCached = SortResults(visibleCached, sortMode);
            return new SearchOutcome(sortedCached, true, false,
                $"Category: {category.Name} ({sortedCached.Count} games)", nsfwCached, false,
                HasMore: cached.Count >= pageSize);
        }

        var url = BuildCategoryPageUrl(category.TagId, sortMode, startOffset, pageSize);
        var res = await _http.GetAsync(url, ct).ConfigureAwait(false);

        if (res.Success && res.Bytes is not null)
        {
            var parsed = ParseSteamCategoryJson(res.Bytes, category.Name, pageSize);
            if (parsed.Count > 0)
            {
                MarkInstalled(parsed);
                await CheckNsfwMetadataAsync(parsed, ct).ConfigureAwait(false);
                if (startOffset == 0 && sortMode != SortMode.Random)
                    _cache.SaveSearchResults(cacheKey, parsed);
                else
                    _cache.UpsertCatalog(parsed);

                var (visible, nsfwCount) = ApplyNsfwFilter(parsed);
                var sorted = SortResults(visible, sortMode);
                return new SearchOutcome(sorted, false, false,
                    $"Category: {category.Name} ({sorted.Count} games loaded)", nsfwCount, false,
                    HasMore: parsed.Count >= Math.Max(8, pageSize - 4));
            }
        }

        var offline = !res.Success && res.FailureKind == NetworkFailureKind.OfflineOrBlocked;
        var fallback = startOffset == 0 ? (cached ?? _cache.GetRecentCatalog(24)) : [];
        MarkInstalled(fallback);
        var (visibleFallback, nsfwFb) = ApplyNsfwFilter(fallback);
        return new SearchOutcome(SortResults(visibleFallback, sortMode), true, offline,
            offline
                ? $"Network unavailable — showing cached games for {category.Name}"
                : startOffset > 0 ? $"No more games found in {category.Name}." : $"Category {category.Name}: no remote matches",
            nsfwFb,
            false,
            HasMore: false);
    }

    private async Task<SearchOutcome> SearchNsfwCategoryAsync(
        CategoryDefinition category,
        SortMode sortMode,
        int startOffset,
        int pageSize,
        CancellationToken ct)
    {
        var pageIndex = Math.Max(0, startOffset / Math.Max(1, pageSize));
        var cacheKey = $"__cat_nsfw_{category.TagId}_{pageIndex}_{(int)sortMode}_v2";
        var (cached, isFresh) = startOffset == 0 && sortMode != SortMode.Random
            ? _cache.TryGetSearchResults(cacheKey, _config.SearchCacheTtlMinutes)
            : (null, false);

        if (isFresh && cached is { Count: > 0 })
        {
            var verifiedCached = cached.Where(g => g.IsNsfw).ToList();
            if (verifiedCached.Count > 0)
            {
                MarkInstalled(verifiedCached);
                var sortedCached = SortResults(verifiedCached, sortMode);
                return new SearchOutcome(sortedCached, true, false,
                    $"Category: {category.Name} ({sortedCached.Count} verified 18+ games)", 0, true,
                    HasMore: pageIndex < 2);
            }
        }

        string[] queryBatch = (category.TagId, pageIndex) switch
        {
            (9130, 0) => ["hentai", "hentai uncensored", "waifu", "ecchi"],
            (9130, 1) => ["lewd", "succubus", "nekopara", "hentai girl"],
            (9130, _) => ["hentai story", "harem", "uncensored anime", "hentai puzzle"],
            (6650, 0) => ["uncensored 18+", "nudity", "erotic", "succubus"],
            (6650, 1) => ["lewd", "stripper", "brothel", "milf"],
            (6650, _) => ["erotic", "18+ content", "adult only", "nsfw"],
            (_, 0) => ["nsfw", "adult only", "18+ uncensored", "erotic"],
            (_, 1) => ["hentai", "lewd", "succubus", "adult"],
            _ => ["milf", "brothel", "harem", "uncensored"]
        };

        var fetchTasks = new List<Task<List<GameResult>>>();
        foreach (var q in queryBatch)
        {
            fetchTasks.Add(FetchStoreAndToolsForNsfwQueryAsync(q, ct));
        }

        // Also pull Steam Hentai+Nudity paired tag page (`9130,6650`) to catch verified 18+ visual novels.
        var tagUrl = $"{_config.SourceUrls.SteamCategorySearch.Replace("{tagId}", "9130,6650")}&start={startOffset}&count=36";
        fetchTasks.Add(FetchTagJsonAsync(tagUrl, category.Name, 36, ct));

        var batches = await Task.WhenAll(fetchTasks).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var merged = batches
            .SelectMany(b => b)
            .DistinctBy(g => g.AppId)
            .ToList();

        // Strictly verify NSFW metadata (AppDetails content_descriptors 3/4, adult notes, or explicit 18+ title keywords)
        // so mainstream SFW titles like GTA V, RDR2, Marvel Rivals, or Blue Archive are filtered out.
        await CheckNsfwMetadataAsync(merged, ct, forceMetadataCheck: true).ConfigureAwait(false);
        foreach (var g in merged)
        {
            if (!g.IsNsfw && NsfwFilterService.IsGameNsfw(g))
                g.IsNsfw = true;
        }

        var verifiedNsfw = merged.Where(g => g.IsNsfw).ToList();
        if (verifiedNsfw.Count > 0)
        {
            MarkInstalled(verifiedNsfw);
            _cache.UpsertCatalog(verifiedNsfw);
            if (startOffset == 0 && sortMode != SortMode.Random)
                _cache.SaveSearchResults(cacheKey, verifiedNsfw);

            var sorted = SortResults(verifiedNsfw, sortMode);
            return new SearchOutcome(sorted, false, false,
                $"Category: {category.Name} ({sorted.Count} verified 18+ games)", 0, true,
                HasMore: pageIndex < 2);
        }

        var localNsfw = startOffset == 0
            ? (cached ?? _cache.GetRecentCatalog(80)).Where(g => g.IsNsfw || NsfwFilterService.IsGameNsfw(g)).DistinctBy(g => g.AppId).ToList()
            : [];
        MarkInstalled(localNsfw);
        return new SearchOutcome(SortResults(localNsfw, sortMode), true, false,
            localNsfw.Count > 0
                ? $"Category: {category.Name} ({localNsfw.Count} cached 18+ games)"
                : $"No verified 18+ results found for {category.Name}.",
            0, true, HasMore: false);
    }

    private async Task<List<GameResult>> FetchStoreAndToolsForNsfwQueryAsync(string query, CancellationToken ct)
    {
        var t1 = SearchSteamStoreAsync(query, ct);
        var t2 = SearchSteamToolsSiteAsync(query, ct);
        var results = await Task.WhenAll(t1, t2).ConfigureAwait(false);
        return results.SelectMany(r => r.Items).ToList();
    }

    private async Task<List<GameResult>> FetchTagJsonAsync(string url, string categoryName, int maxItems, CancellationToken ct)
    {
        var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!res.Success || res.Bytes is null)
            return [];
        return ParseSteamCategoryJson(res.Bytes, categoryName, maxItems);
    }

    public string BuildCategoryPageUrl(int tagId, SortMode sortMode, int startOffset, int pageSize)
    {
        var baseUrl = _config.SourceUrls.SteamCategorySearch.Replace("{tagId}", tagId.ToString());
        var effectiveStart = sortMode == SortMode.Random && startOffset == 0
            ? RandomNumberGenerator.GetInt32(0, 120)
            : startOffset;

        var sortParam = sortMode switch
        {
            SortMode.Newest => "&sort_by=Released_DESC",
            SortMode.Top => "&sort_by=Reviews_DESC",
            _ => string.Empty
        };

        return $"{baseUrl}{sortParam}&start={effectiveStart}&count={pageSize}";
    }

    public List<GameResult> ParseSteamCategoryJson(byte[] jsonBytes, string categoryName, int maxItems = 36)
    {
        var list = new List<GameResult>();
        try
        {
            using var doc = JsonDocument.Parse(jsonBytes);
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return list;

            var rank = 1;
            foreach (var item in items.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;
                var logo = item.TryGetProperty("logo", out var lProp) ? lProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(logo)) continue;

                var m = AppIdInLogoRegex().Match(logo);
                if (!m.Success || !int.TryParse(m.Groups[1].Value, out var appId) || appId <= 0)
                    continue;

                var gr = CreateGameResult(appId, name, $"Category:{categoryName}");
                gr.PopularityRank = rank++;
                gr.StoreTinyImageUrl = logo;
                list.Add(gr);
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("SEARCH", $"Category JSON parse error: {ex.Message}");
        }

        return list.DistinctBy(g => g.AppId).Take(maxItems).ToList();
    }

    public async Task<SearchOutcome> BrowseBySortAsync(SortMode sortMode, CancellationToken ct = default)
    {
        var cached = _cache.GetRecentCatalog(36);
        if (sortMode == SortMode.Relevance && cached.Count > 0)
        {
            MarkInstalled(cached);
            var (vis, nsfw) = ApplyNsfwFilter(cached);
            return new SearchOutcome(vis, FromCacheOnly: true, NetworkOffline: false,
                $"Showing {vis.Count} cached games", nsfw);
        }

        // For Random sort, sample a truly random page offset from Steam's full catalog instead of the same 30 featured titles.
        if (sortMode == SortMode.Random)
        {
            var randomStart = RandomNumberGenerator.GetInt32(0, 1200);
            var randomUrl = $"https://store.steampowered.com/search/results/?category1=998&start={randomStart}&count=36&json=1";
            var randRes = await _http.GetAsync(randomUrl, ct).ConfigureAwait(false);
            if (randRes.Success && randRes.Bytes is not null)
            {
                var parsedRandom = ParseSteamCategoryJson(randRes.Bytes, "Random", 36);
                if (parsedRandom.Count > 0)
                {
                    await CheckNsfwMetadataAsync(parsedRandom, ct).ConfigureAwait(false);
                    _cache.UpsertCatalog(parsedRandom);
                    var (visRand, nsfwRand) = ApplyNsfwFilter(parsedRandom);
                    var shuffled = SortResults(visRand, SortMode.Random);
                    MarkInstalled(shuffled);
                    return new SearchOutcome(shuffled, FromCacheOnly: false, NetworkOffline: false,
                        $"Showing {shuffled.Count} random games (pool offset {randomStart})", nsfwRand, HasMore: true);
                }
            }
        }

        var url = _config.SourceUrls.SteamFeaturedCategories;
        var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (res.Success && res.Bytes is not null)
        {
            var parsed = ParseFeaturedCategories(res.Bytes, sortMode);
            if (parsed.Count > 0)
            {
                await CheckNsfwMetadataAsync(parsed, ct).ConfigureAwait(false);
                _cache.UpsertCatalog(parsed);
                var (vis, nsfw) = ApplyNsfwFilter(parsed);
                var sorted = SortResults(vis, sortMode);
                MarkInstalled(sorted);
                return new SearchOutcome(sorted, FromCacheOnly: false, NetworkOffline: false,
                    $"Showing {sorted.Count} {sortMode.ToString().ToLowerInvariant()} titles", nsfw);
            }
        }

        MarkInstalled(cached);
        var offline = !res.Success && res.FailureKind == NetworkFailureKind.OfflineOrBlocked;
        var (visFb, nsfwFb) = ApplyNsfwFilter(cached);
        var fallbackSorted = SortResults(visFb, sortMode);
        var msg = fallbackSorted.Count > 0
            ? (offline ? $"Network unavailable — showing {fallbackSorted.Count} cached games" : $"Showing {fallbackSorted.Count} cached games")
            : "Type a game name or Steam AppID to search.";
        return new SearchOutcome(fallbackSorted, FromCacheOnly: true, NetworkOffline: offline, msg, nsfwFb);
    }

    public List<GameResult> GetLoadedSteamApps()
    {
        var stPluginDir = ConfigService.GetStPluginDir(_config.SteamPath);
        var builtinLuaDir = ConfigService.ResolveWorkspacePath(_config, _config.DownloadDir);
        var byAppId = new Dictionary<int, GameResult>();

        foreach (var (dir, sourceTag) in new[] { (builtinLuaDir, "built-in"), (stPluginDir, "stplug-in") })
        {
            if (!System.IO.Directory.Exists(dir)) continue;

            foreach (var file in System.IO.Directory.GetFiles(dir, "*.lua"))
            {
                var stem = System.IO.Path.GetFileNameWithoutExtension(file);
                if (!int.TryParse(stem, out var appId) || appId <= 0 || byAppId.ContainsKey(appId))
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
                        HeaderImageUrl = catalogMatch.HeaderImageUrl,
                        StoreTinyImageUrl = catalogMatch.StoreTinyImageUrl,
                        HasLua = true,
                        HasManifest = catalogMatch.HasManifest,
                        IsInstalledInSteam = true,
                        IsNsfw = catalogMatch.IsNsfw,
                        Sources = [sourceTag, .. catalogMatch.Sources],
                        CachedAtUtc = new DateTimeOffset(System.IO.File.GetLastWriteTimeUtc(file), TimeSpan.Zero)
                    }
                    : CreateGameResult(appId, $"AppID {appId}", sourceTag);

                item.HasLua = true;
                item.IsInstalledInSteam = true;
                byAppId[appId] = item;
            }
        }

        return byAppId.Values.OrderByDescending(r => r.CachedAtUtc).ToList();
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

    private (List<GameResult> Visible, int FilteredCount) ApplyNsfwFilter(IEnumerable<GameResult> items)
    {
        var list = items.ToList();
        foreach (var item in list)
        {
            if (!item.IsNsfw)
            {
                var cachedMeta = _cache.TryGetMetadata(item.AppId, _config.MetadataCacheTtlMinutes, allowStale: true);
                if (NsfwFilterService.IsGameNsfw(item, cachedMeta))
                    item.IsNsfw = true;
            }
        }

        if (_config.ShowNsfwContent)
            return (list, 0);

        var visible = list.Where(r => !r.IsNsfw).ToList();
        return (visible, list.Count - visible.Count);
    }

    private async Task CheckNsfwMetadataAsync(List<GameResult> items, CancellationToken ct, bool forceMetadataCheck = false)
    {
        if ((!forceMetadataCheck && _config.ShowNsfwContent) || _metadata is null || items.Count == 0)
            return;

        using var throttle = new SemaphoreSlim(8, 8);
        var tasks = items.Select(async item =>
        {
            if (item.IsNsfw) return;

            var meta = _cache.TryGetMetadata(item.AppId, _config.MetadataCacheTtlMinutes, allowStale: true);
            if (meta is null)
            {
                await throttle.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    meta = await _metadata.GetMetadataAsync(item.AppId, ct).ConfigureAwait(false);
                }
                finally
                {
                    throttle.Release();
                }
            }

            if (meta is not null)
            {
                if (NsfwFilterService.IsGameNsfw(item, meta))
                    item.IsNsfw = true;
                if (string.IsNullOrWhiteSpace(item.HeaderImageUrl) && !string.IsNullOrWhiteSpace(meta.HeaderImageUrl))
                    item.HeaderImageUrl = meta.HeaderImageUrl;
                if (item.RecommendationsCount == 0 && meta.RecommendationsCount > 0)
                    item.RecommendationsCount = meta.RecommendationsCount;
                if (item.MetacriticScore == 0 && meta.MetacriticScore > 0)
                    item.MetacriticScore = meta.MetacriticScore;
                if (!item.ReleaseDateUtc.HasValue && meta.ReleaseDateUtc.HasValue)
                {
                    item.ReleaseDateUtc = meta.ReleaseDateUtc;
                    item.ReleaseDateText = meta.ReleaseDateText;
                }
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static List<GameResult> ShuffleCopy(List<GameResult> list)
    {
        var copy = new List<GameResult>(list);
        for (var i = copy.Count - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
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
                    if (item.TryGetProperty("large_capsule_image", out var lc))
                        gr.HeaderImageUrl = lc.GetString();
                    list.Add(gr);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("SEARCH", $"Featured categories parse failed: {ex.Message}");
        }

        return list.DistinctBy(g => g.AppId).Take(36).ToList();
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
            var meta = MetadataService.ParseAppDetailsMetadata(appId, res.Bytes);
            if (meta is null || string.IsNullOrWhiteSpace(meta.Title))
                return SourceSearchResult.Ok([]);

            var gr = CreateGameResult(appId, meta.Title, "SteamAppDetails");
            gr.HeaderImageUrl = meta.HeaderImageUrl;
            gr.IsNsfw = meta.IsNsfw;
            gr.ReleaseDateUtc = meta.ReleaseDateUtc;
            gr.ReleaseDateText = meta.ReleaseDateText;
            gr.RecommendationsCount = meta.RecommendationsCount;
            gr.MetacriticScore = meta.MetacriticScore;
            return SourceSearchResult.Ok([gr]);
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
        IsNsfw = NsfwFilterService.IsGameNsfw(new GameResult { AppId = appId, Title = title }),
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
                if (item.IsNsfw) existing.IsNsfw = true;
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

        return SortResults(map.Values, sortMode).Take(36).ToList();
    }

    private void MarkInstalled(IEnumerable<GameResult> results)
    {
        foreach (var r in results)
        {
            r.IsInstalledInSteam = ConfigService.IsAppInstalledInSteam(_config.SteamPath, r.AppId, _config);
        }
    }

    private sealed record SourceSearchResult(bool Succeeded, bool OfflineOrBlocked, List<GameResult> Items, string? Error)
    {
        public static SourceSearchResult Ok(List<GameResult> items) => new(true, false, items, null);
        public static SourceSearchResult Fail(bool offline, string? error) => new(false, offline, [], error);
    }
}
