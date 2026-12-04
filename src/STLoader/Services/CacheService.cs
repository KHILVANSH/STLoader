using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Manages on-disk caching for search results, game catalog, artifact probes, posters, and downloaded files.
/// </summary>
public sealed class CacheService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _cacheRoot;
    private readonly string _searchDir;
    private readonly string _probeDir;
    private readonly string _posterDir;
    private readonly string _artifactsDir;
    private readonly string _metadataDir;
    private readonly string _catalogPath;
    private readonly object _catalogLock = new();
    private List<GameResult>? _catalogMemoryCache;

    public CacheService(string cacheRoot)
    {
        _cacheRoot = cacheRoot;
        _searchDir = Path.Combine(_cacheRoot, "search");
        _probeDir = Path.Combine(_cacheRoot, "probes");
        _posterDir = Path.Combine(_cacheRoot, "posters");
        _artifactsDir = Path.Combine(_cacheRoot, "artifacts");
        _metadataDir = Path.Combine(_cacheRoot, "metadata");
        _catalogPath = Path.Combine(_cacheRoot, "catalog.json");

        EnsureDirectories();
    }

    private void EnsureDirectories()
    {
        try
        {
            Directory.CreateDirectory(_cacheRoot);
            Directory.CreateDirectory(_searchDir);
            Directory.CreateDirectory(_probeDir);
            Directory.CreateDirectory(_posterDir);
            Directory.CreateDirectory(_artifactsDir);
            Directory.CreateDirectory(_metadataDir);
        }
        catch
        {
            // Non-fatal if path is read-only.
        }
    }

    public string GetPosterCachePath(int appId) => Path.Combine(_posterDir, $"{appId}.jpg");
    public string GetArtifactCacheDir(int appId) => Path.Combine(_artifactsDir, appId.ToString());

    public byte[]? TryReadPoster(int appId)
    {
        var path = GetPosterCachePath(appId);
        if (!File.Exists(path)) return null;
        try
        {
            var bytes = File.ReadAllBytes(path);
            return bytes.Length > 0 ? bytes : null;
        }
        catch
        {
            return null;
        }
    }

    public void SavePoster(int appId, byte[] imageBytes)
    {
        if (imageBytes.Length == 0) return;
        try
        {
            Directory.CreateDirectory(_posterDir);
            File.WriteAllBytes(GetPosterCachePath(appId), imageBytes);
        }
        catch
        {
            // Ignore cache write failures.
        }
    }

    public (List<GameResult>? Results, bool IsFresh) TryGetSearchResults(string normalizedQuery, int ttlMinutes)
    {
        var path = GetSearchCachePath(normalizedQuery);
        if (!File.Exists(path)) return (null, false);

        try
        {
            var entry = JsonSerializer.Deserialize<SearchCacheEntry>(File.ReadAllText(path), JsonOptions);
            if (entry is null || entry.Results is null) return (null, false);
            var age = DateTimeOffset.UtcNow - entry.SavedAtUtc;
            var fresh = age <= TimeSpan.FromMinutes(Math.Max(1, ttlMinutes));
            return (entry.Results, fresh);
        }
        catch
        {
            return (null, false);
        }
    }

    public void SaveSearchResults(string normalizedQuery, List<GameResult> results)
    {
        try
        {
            Directory.CreateDirectory(_searchDir);
            var entry = new SearchCacheEntry
            {
                Query = normalizedQuery,
                SavedAtUtc = DateTimeOffset.UtcNow,
                Results = results
            };
            File.WriteAllText(GetSearchCachePath(normalizedQuery), JsonSerializer.Serialize(entry, JsonOptions));
            UpsertCatalog(results);
        }
        catch
        {
            // Ignore cache write errors.
        }
    }

    public List<GameResult> SearchLocalCatalog(string rawQuery, int maxResults = 40)
    {
        List<GameResult> catalog;
        lock (_catalogLock)
        {
            catalog = LoadCatalogUnsafe();
        }

        if (catalog.Count == 0)
            return [];

        var scored = new List<GameResult>();
        foreach (var item in catalog)
        {
            var (kind, score) = TitleNormalizer.ScoreMatch(rawQuery, item.AppId, item.Title);
            if (kind == MatchKind.ExactAppId || score >= 900)
            {
                scored.Add(new GameResult
                {
                    AppId = item.AppId,
                    Title = item.Title,
                    NormalizedTitle = item.NormalizedTitle,
                    PosterUrl = item.PosterUrl,
                    FallbackPosterUrl = item.FallbackPosterUrl,
                    HasLua = item.HasLua,
                    HasManifest = item.HasManifest,
                    MatchKind = kind,
                    MatchScore = score,
                    Sources = item.Sources.Contains("LocalCache") ? [.. item.Sources] : ["LocalCache", .. item.Sources],
                    CachedAtUtc = item.CachedAtUtc
                });
            }
        }

        return scored
            .OrderBy(r => (int)r.MatchKind)
            .ThenByDescending(r => r.MatchScore)
            .ThenBy(r => r.AppId)
            .Take(maxResults)
            .ToList();
    }

    public List<GameResult> GetRecentCatalog(int maxResults = 30)
    {
        lock (_catalogLock)
        {
            return LoadCatalogUnsafe()
                .OrderByDescending(g => g.CachedAtUtc)
                .Take(maxResults)
                .ToList();
        }
    }

    public void UpsertCatalog(IEnumerable<GameResult> games)
    {
        lock (_catalogLock)
        {
            try
            {
                var list = LoadCatalogUnsafe();
                var map = list.ToDictionary(g => g.AppId);
                foreach (var g in games)
                {
                    if (g.AppId <= 0 || string.IsNullOrWhiteSpace(g.Title))
                        continue;

                    if (map.TryGetValue(g.AppId, out var existing))
                    {
                        existing.Title = g.Title;
                        existing.NormalizedTitle = TitleNormalizer.NormalizeTitle(g.Title);
                        if (!string.IsNullOrWhiteSpace(g.PosterUrl)) existing.PosterUrl = g.PosterUrl;
                        if (!string.IsNullOrWhiteSpace(g.FallbackPosterUrl)) existing.FallbackPosterUrl = g.FallbackPosterUrl;
                        if (g.HasLua.HasValue) existing.HasLua = g.HasLua;
                        if (g.HasManifest.HasValue) existing.HasManifest = g.HasManifest;
                        existing.CachedAtUtc = DateTimeOffset.UtcNow;
                    }
                    else
                    {
                        map[g.AppId] = new GameResult
                        {
                            AppId = g.AppId,
                            Title = g.Title,
                            NormalizedTitle = TitleNormalizer.NormalizeTitle(g.Title),
                            PosterUrl = g.PosterUrl,
                            FallbackPosterUrl = g.FallbackPosterUrl,
                            HasLua = g.HasLua,
                            HasManifest = g.HasManifest,
                            CachedAtUtc = DateTimeOffset.UtcNow,
                            Sources = [.. g.Sources]
                        };
                    }
                }

                // Keep catalog bounded to 800 most recent entries to limit idle RAM footprint.
                var pruned = map.Values
                    .OrderByDescending(x => x.CachedAtUtc)
                    .Take(800)
                    .ToList();

                _catalogMemoryCache = pruned;
                Directory.CreateDirectory(_cacheRoot);
                File.WriteAllText(_catalogPath, JsonSerializer.Serialize(pruned, JsonOptions));
            }
            catch
            {
                // Ignore catalog persistence failure.
            }
        }
    }

    public ArtifactAvailability? TryGetArtifactProbe(int appId, int ttlMinutes, bool allowStale = false)
    {
        var path = Path.Combine(_probeDir, $"{appId}.json");
        if (!File.Exists(path)) return null;
        try
        {
            var probe = JsonSerializer.Deserialize<ArtifactAvailability>(File.ReadAllText(path), JsonOptions);
            if (probe is null) return null;
            if (!allowStale && DateTimeOffset.UtcNow - probe.CheckedAtUtc > TimeSpan.FromMinutes(Math.Max(1, ttlMinutes)))
                return null;
            return probe;
        }
        catch
        {
            return null;
        }
    }

    public void SaveArtifactProbe(ArtifactAvailability probe)
    {
        try
        {
            Directory.CreateDirectory(_probeDir);
            File.WriteAllText(Path.Combine(_probeDir, $"{probe.AppId}.json"), JsonSerializer.Serialize(probe, JsonOptions));
        }
        catch
        {
            // Ignore cache write errors.
        }
    }

    public GameMetadata? TryGetMetadata(int appId, int ttlMinutes, bool allowStale = false)
    {
        var path = Path.Combine(_metadataDir, $"{appId}.json");
        if (!File.Exists(path)) return null;
        try
        {
            var meta = JsonSerializer.Deserialize<GameMetadata>(File.ReadAllText(path), JsonOptions);
            if (meta is null) return null;
            if (!allowStale && DateTimeOffset.UtcNow - meta.FetchedAtUtc > TimeSpan.FromMinutes(Math.Max(1, ttlMinutes)))
                return null;
            return meta;
        }
        catch
        {
            return null;
        }
    }

    public void SaveMetadata(GameMetadata meta)
    {
        try
        {
            Directory.CreateDirectory(_metadataDir);
            File.WriteAllText(Path.Combine(_metadataDir, $"{meta.AppId}.json"), JsonSerializer.Serialize(meta, JsonOptions));
        }
        catch
        {
            // Ignore cache write errors.
        }
    }

    public GameResult? TryFindInCatalog(int appId)
    {
        lock (_catalogLock)
        {
            return LoadCatalogUnsafe().FirstOrDefault(g => g.AppId == appId);
        }
    }

    public int ClearVolatileCaches()
    {
        var deleted = 0;
        foreach (var dir in new[] { _searchDir, _probeDir, _posterDir, _metadataDir })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { File.Delete(f); deleted++; } catch { /* Skip locked files */ }
            }
        }
        return deleted;
    }

    public ArtifactBundle? TryLoadCachedArtifacts(int appId)
    {
        var dir = GetArtifactCacheDir(appId);
        if (!Directory.Exists(dir)) return null;

        try
        {
            var files = new List<ArtifactFile>();
            foreach (var filePath in Directory.GetFiles(dir))
            {
                var name = Path.GetFileName(filePath);
                var kind = ArtifactValidator.ClassifyExtension(name);
                if (kind is null) continue;

                var bytes = File.ReadAllBytes(filePath);
                var check = ArtifactValidator.Validate(name, bytes);
                if (!check.IsValid) continue;

                files.Add(new ArtifactFile
                {
                    FileName = name,
                    Kind = kind.Value,
                    Content = bytes,
                    SourceUrl = "local-cache",
                    CachedDownloadPath = filePath
                });
            }

            if (files.Count == 0 || !files.Any(f => f.Kind == ArtifactKind.Lua))
                return null;

            return new ArtifactBundle
            {
                AppId = appId,
                SourceSummary = "Local Artifact Cache",
                Files = files,
                FromLocalCache = true
            };
        }
        catch
        {
            return null;
        }
    }

    public void SaveArtifactsToCache(int appId, IEnumerable<ArtifactFile> files)
    {
        var dir = GetArtifactCacheDir(appId);
        Directory.CreateDirectory(dir);
        foreach (var f in files)
        {
            try
            {
                File.WriteAllBytes(Path.Combine(dir, f.FileName), f.Content);
            }
            catch
            {
                // Ignore individual cache write errors.
            }
        }
    }

    private List<GameResult> LoadCatalogUnsafe()
    {
        if (_catalogMemoryCache is not null)
            return _catalogMemoryCache;

        if (!File.Exists(_catalogPath))
        {
            _catalogMemoryCache = [];
            return _catalogMemoryCache;
        }
        try
        {
            _catalogMemoryCache = JsonSerializer.Deserialize<List<GameResult>>(File.ReadAllText(_catalogPath), JsonOptions) ?? [];
            return _catalogMemoryCache;
        }
        catch
        {
            _catalogMemoryCache = [];
            return _catalogMemoryCache;
        }
    }

    private string GetSearchCachePath(string normalizedQuery)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedQuery.ToLowerInvariant())))[..16];
        return Path.Combine(_searchDir, $"{hash}.json");
    }

    private sealed class SearchCacheEntry
    {
        public string Query { get; set; } = string.Empty;
        public DateTimeOffset SavedAtUtc { get; set; }
        public List<GameResult> Results { get; set; } = [];
    }
}
