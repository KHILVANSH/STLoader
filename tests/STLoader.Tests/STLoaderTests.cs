using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using STLoader.Models;
using STLoader.Services;
using Xunit;

namespace STLoader.Tests;

public sealed class STLoaderTests : IDisposable
{
    private readonly string _tempDir;

    public STLoaderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "STLoaderTests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public void TitleNormalizer_ExtractsExactAppId_AndStripsJunk()
    {
        Assert.Equal(814380, TitleNormalizer.TryExtractAppId("814380"));
        Assert.Equal(814380, TitleNormalizer.TryExtractAppId("https://store.steampowered.com/app/814380/Sekiro/"));
        Assert.Equal(814380, TitleNormalizer.TryExtractAppId("https://steamdb.info/app/814380/info/"));
        Assert.Equal("sekiro shadows die twice", TitleNormalizer.NormalizeTitle("Sekiro™: Shadows Die Twice®"));
        Assert.Equal("Hollow Knight", TitleNormalizer.CleanSearchQuery("  Hollow: Knight™!! "));
    }

    [Fact]
    public void TitleNormalizer_PrefersExactAppId_OverFuzzyTitle()
    {
        var exact = TitleNormalizer.ScoreMatch("814380", 814380, "Sekiro: Shadows Die Twice");
        var fuzzy = TitleNormalizer.ScoreMatch("814380", 814389, "814380 Simulator");
        Assert.Equal(MatchKind.ExactAppId, exact.Kind);
        Assert.True(exact.Score > fuzzy.Score);

        var exactTitle = TitleNormalizer.ScoreMatch("sekiro shadows die twice", 814380, "Sekiro™: Shadows Die Twice");
        var fuzzyTitle = TitleNormalizer.ScoreMatch("sekiro shadows die twice", 999, "Shadows Die Twice Clone");
        Assert.Equal(MatchKind.ExactTitle, exactTitle.Kind);
        Assert.True(exactTitle.Score > fuzzyTitle.Score);
    }

    [Fact]
    public void ArtifactValidator_ValidatesLuaManifestAndRejectsHtmlErrors()
    {
        var validLua = Encoding.UTF8.GetBytes("addappid(814380)\nsetManifestid(814381,\"7598923580425802222\")\n");
        Assert.True(ArtifactValidator.Validate("814380.lua", validLua).IsValid);

        var htmlError = Encoding.UTF8.GetBytes("<!DOCTYPE html><html><body>403 Forbidden</body></html>");
        Assert.False(ArtifactValidator.Validate("814380.lua", htmlError).IsValid);
        Assert.False(ArtifactValidator.Validate("814381_123.manifest", htmlError).IsValid);
        Assert.False(ArtifactValidator.Validate("814380.lua", []).IsValid);

        var validManifest = new byte[] { 0xD0, 0x17, 0xF6, 0x71, 0x01, 0x02, 0x03, 0x04, 0, 0, 0, 0, 0, 0, 0, 0 };
        Assert.True(ArtifactValidator.Validate("814381_7598923580425802222.manifest", validManifest).IsValid);

        var badMagicManifest = new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0, 0, 0, 0, 0, 0, 0, 0 };
        Assert.False(ArtifactValidator.Validate("814381_7598923580425802222.manifest", badMagicManifest).IsValid);
    }

    [Fact]
    public void BackupService_CreatesTimestampedBackupBeforeOverwrite()
    {
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        var backupSvc = new BackupService(Path.Combine(_tempDir, "backups"), logger);
        var target = Path.Combine(_tempDir, "steam", "config", "stplug-in", "814380.lua");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "addappid(814380)\n-- old");

        var sessionDir = backupSvc.CreateSessionDirectoryPath(new DateTime(2026, 11, 27, 16, 5, 30));
        var backupFile = backupSvc.BackupIfExists(target, sessionDir, "stplug-in");

        Assert.NotNull(backupFile);
        Assert.Contains("20261127-160530", backupFile);
        Assert.True(File.Exists(backupFile));
        Assert.Equal("addappid(814380)\n-- old", File.ReadAllText(backupFile));
    }

    [Fact]
    public void SearchService_ParsesSteamDbHtml()
    {
        var config = new AppConfig();
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        var cache = new CacheService(Path.Combine(_tempDir, "cache"));
        using var http = new ResilientHttpClient(config, logger, new StubHandler(_ => throw new HttpRequestException("offline")));
        var search = new SearchService(config, cache, http, logger);

        const string sampleHtml = """
            <table>
              <tr class="app" data-appid="814380">
                <td>814380</td>
                <td><a href="/app/814380/info/">Sekiro&trade;: Shadows Die Twice</a></td>
              </tr>
              <tr class="app" data-appid="1245620">
                <td>1245620</td>
                <td><a href="/app/1245620/info/">ELDEN RING</a></td>
              </tr>
            </table>
            """;

        var parsed = search.ParseSteamDbSearchHtml(sampleHtml);
        Assert.Equal(2, parsed.Count);
        Assert.Equal(814380, parsed[0].AppId);
        Assert.Equal("Sekiro™: Shadows Die Twice", parsed[0].Title);
        Assert.Equal(1245620, parsed[1].AppId);
    }

    [Fact]
    public async Task SearchService_DegradesGracefullyWhenNetworkBlocked_UsingLocalCache()
    {
        var config = new AppConfig { MaxRetries = 0, RetryBaseDelayMs = 50, SteamPath = _tempDir };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        var cache = new CacheService(Path.Combine(_tempDir, "cache"));

        // Seed local catalog before going offline.
        cache.UpsertCatalog([
            new GameResult { AppId = 814380, Title = "Sekiro: Shadows Die Twice", Sources = ["SteamStore"] }
        ]);

        var offlineHandler = new StubHandler(_ =>
            throw new HttpRequestException("Firewall blocked", new SocketException((int)SocketError.AccessDenied)));

        using var http = new ResilientHttpClient(config, logger, offlineHandler);
        var search = new SearchService(config, cache, http, logger);

        var outcome = await search.SearchAsync("sekiro");
        Assert.True(outcome.NetworkOffline);
        Assert.True(outcome.FromCacheOnly);
        Assert.Single(outcome.Results);
        Assert.Equal(814380, outcome.Results[0].AppId);
    }

    [Fact]
    public async Task SteamInstallerService_DownloadsValidatesBacksUpAndWritesToSteam()
    {
        var steamDir = Path.Combine(_tempDir, "Steam");
        var stPluginDir = Path.Combine(steamDir, "config", "stplug-in");
        Directory.CreateDirectory(stPluginDir);
        File.WriteAllText(Path.Combine(stPluginDir, "814380.lua"), "addappid(814380)\n-- previous");

        var config = new AppConfig
        {
            SteamPath = steamDir,
            InjectionMode = InjectionEngineMode.SteamToolsFallback,
            MaxRetries = 0,
            RetryBaseDelayMs = 50
        };

        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        var cacheDir = Path.Combine(_tempDir, "cache");
        var cache = new CacheService(cacheDir);
        var manifestBytes = new byte[] { 0xD0, 0x17, 0xF6, 0x71, 0x11, 0x22, 0x33, 0x44, 0, 0, 0, 0, 0, 0, 0, 0 };
        var luaText = "addappid(814381, 1, \"abcd\")\nsetManifestid(814381, \"7598923580425802222\")\n";

        var handler = new StubHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("api.github.com"))
            {
                const string treeJson = """{"tree":[{"path":"814380.lua"},{"path":"814381_7598923580425802222.manifest"}]}""";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(treeJson, Encoding.UTF8, "application/json") };
            }
            if (url.EndsWith("814380.lua"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(luaText)) };
            }
            if (url.EndsWith(".manifest"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifestBytes) };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new ResilientHttpClient(config, logger, handler);
        var artifacts = new ArtifactService(config, cache, http, logger, Path.Combine(_tempDir, "downloads"));
        var backups = new BackupService(Path.Combine(_tempDir, "backups"), logger);
        var installer = new SteamInstallerService(config, artifacts, backups, logger, cacheDir);

        var game = new GameResult { AppId = 814380, Title = "Sekiro: Shadows Die Twice" };
        var steps = new List<InstallStepProgress>();
        var progress = new Progress<InstallStepProgress>(s => steps.Add(s));

        var result = await installer.InstallAsync(game, progress);

        Assert.True(result.Succeeded);
        Assert.Single(result.BackedUpFiles);
        Assert.Equal(2, result.WrittenFiles.Count);

        var installedLua = File.ReadAllText(Path.Combine(stPluginDir, "814380.lua"));
        Assert.Contains("addappid(814380)", installedLua);
        Assert.True(File.Exists(Path.Combine(steamDir, "depotcache", "814381_7598923580425802222.manifest")));
        Assert.True(File.Exists(result.LogFilePath));
    }

    [Fact]
    public void SearchService_SortsByRelevanceTopNewestAndRandom()
    {
        var config = new AppConfig();
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        var cache = new CacheService(Path.Combine(_tempDir, "cache"));
        using var http = new ResilientHttpClient(config, logger, new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var search = new SearchService(config, cache, http, logger);

        var items = new List<GameResult>
        {
            new() { AppId = 100, Title = "Alpha", MatchKind = MatchKind.Fuzzy, MatchScore = 200, RecommendationsCount = 500, ReleaseDateUtc = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero) },
            new() { AppId = 200, Title = "Beta", MatchKind = MatchKind.ExactTitle, MatchScore = 9000, RecommendationsCount = 100, ReleaseDateUtc = new DateTimeOffset(2025, 5, 1, 0, 0, 0, TimeSpan.Zero) },
            new() { AppId = 300, Title = "Gamma", MatchKind = MatchKind.PrefixTitle, MatchScore = 7000, RecommendationsCount = 10000, MetacriticScore = 92, ReleaseDateUtc = new DateTimeOffset(2022, 3, 1, 0, 0, 0, TimeSpan.Zero) }
        };

        Assert.Equal(200, search.SortResults(items, SortMode.Relevance)[0].AppId);
        Assert.Equal(300, search.SortResults(items, SortMode.Top)[0].AppId);
        Assert.Equal(200, search.SortResults(items, SortMode.Newest)[0].AppId);
        Assert.Equal(3, search.SortResults(items, SortMode.Random).Count);
    }

    [Fact]
    public void MetadataService_ParsesTrailersScreenshotsAndMetrics()
    {
        const string json = """
        {
          "814380": {
            "success": true,
            "data": {
              "name": "Sekiro",
              "header_image": "https://example.invalid/header.jpg",
              "recommendations": { "total": 250000 },
              "metacritic": { "score": 88 },
              "release_date": { "date": "21 Mar, 2019" },
              "movies": [
                {
                  "name": "Launch Trailer",
                  "thumbnail": "https://example.invalid/thumb.jpg",
                  "hls_h264": "https://example.invalid/trailer.m3u8"
                }
              ],
              "screenshots": [
                {
                  "path_thumbnail": "https://example.invalid/ss1_thumb.jpg",
                  "path_full": "https://example.invalid/ss1_full.jpg"
                }
              ]
            }
          }
        }
        """;

        var meta = MetadataService.ParseAppDetailsMetadata(814380, Encoding.UTF8.GetBytes(json));
        Assert.NotNull(meta);
        Assert.Equal(250000, meta.RecommendationsCount);
        Assert.Equal(88, meta.MetacriticScore);
        Assert.Equal(2019, meta.ReleaseDateUtc?.Year);
        Assert.Equal("https://example.invalid/header.jpg", meta.HeaderImageUrl);
        Assert.Equal("https://example.invalid/trailer.m3u8", meta.TrailerUrl);
        Assert.Equal(2, meta.MediaItems.Count);
        Assert.Equal(MediaItemKind.Video, meta.MediaItems[0].Kind);
        Assert.Equal(MediaItemKind.Screenshot, meta.MediaItems[1].Kind);
    }

    [Fact]
    public void ThemeAndDefaults_ResolveCorrectly()
    {
        var cfg = new AppConfig();
        Assert.Equal(ThemePreference.SystemDefault, cfg.Theme);
        Assert.False(cfg.AutoUpdateFromRepo);
        Assert.False(ThemeService.ResolveIsLight(ThemePreference.Dark));
        Assert.True(ThemeService.ResolveIsLight(ThemePreference.Light));

        var prereqs = PrerequisiteService.CheckAll(null);
        Assert.Equal(4, prereqs.Count);
        Assert.All(prereqs, p => Assert.StartsWith("https://", p.OfficialDownloadUrl));
    }

    [Fact]
    public async Task UpdateService_DetectsNewerReleaseAndHandlesOffline()
    {
        var config = new AppConfig { UpdateRepo = "example/STLoader" };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));

        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"tag_name":"v9.9.0","html_url":"https://github.com/example/STLoader/releases/tag/v9.9.0","assets":[{"name":"STLoader.exe","browser_download_url":"https://github.com/example/STLoader/releases/download/v9.9.0/STLoader.exe"}]}""")
        });

        using var http = new ResilientHttpClient(config, logger, handler);
        var updater = new UpdateService(config, http, logger);
        var res = await updater.CheckForUpdatesAsync();
        Assert.True(res.Succeeded);
        Assert.True(res.UpdateAvailable);
        Assert.Equal("v9.9.0", res.LatestVersion);

        using var offlineHttp = new ResilientHttpClient(new AppConfig { MaxRetries = 0 }, logger,
            new StubHandler(_ => throw new HttpRequestException("offline")));
        var offlineRes = await new UpdateService(config, offlineHttp, logger).CheckForUpdatesAsync();
        Assert.False(offlineRes.Succeeded);

        // Verify rate-limit-free Atom feed check works even when api.github.com would return 403.
        const string atomXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <feed xmlns="http://www.w3.org/2005/Atom">
          <entry>
            <id>tag:github.com,2008:Repository/123/v9.9.1</id>
            <link type="text/html" rel="alternate" href="https://github.com/example/STLoader/releases/tag/v9.9.1"/>
            <title>STLoader v9.9.1</title>
          </entry>
        </feed>
        """;
        var atomHandler = new StubHandler(req =>
            req.RequestUri!.ToString().EndsWith("releases.atom")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(atomXml) }
                : new HttpResponseMessage(HttpStatusCode.Forbidden));
        using var atomHttp = new ResilientHttpClient(config, logger, atomHandler);
        var atomRes = await new UpdateService(config, atomHttp, logger).CheckForUpdatesAsync();
        Assert.True(atomRes.Succeeded);
        Assert.True(atomRes.UpdateAvailable);
        Assert.Equal("v9.9.1", atomRes.LatestVersion);
        Assert.Equal("https://github.com/example/STLoader/releases/download/v9.9.1/STLoader.exe", atomRes.AssetDownloadUrl);
    }

    [Fact]
    public async Task CloudSaveService_RespectsPerAppLoadedRules()
    {
        var steamDir = Path.Combine(_tempDir, "Steam");
        var cloudRoot = Path.Combine(_tempDir, "CloudDrive");
        Directory.CreateDirectory(cloudRoot);

        var saveDir = Path.Combine(steamDir, "userdata", "1000001", "814380", "remote");
        var statsDir = Path.Combine(steamDir, "appcache", "stats");
        var pluginDir = Path.Combine(steamDir, "config", "stplug-in");
        Directory.CreateDirectory(saveDir);
        Directory.CreateDirectory(statsDir);
        Directory.CreateDirectory(pluginDir);

        File.WriteAllText(Path.Combine(saveDir, "slot0.sl2"), "save");
        File.WriteAllBytes(Path.Combine(statsDir, "UserGameStats_1000001_814380.bin"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(pluginDir, "814380.lua"), "addappid(814380)\n");

        var config = new AppConfig
        {
            SteamPath = steamDir,
            CloudBackup = new CloudBackupConfig
            {
                SyncFolder = cloudRoot,
                PerAppRules =
                {
                    [814380] = new LoadedAppCloudRule { SyncSaves = false, SyncAchievements = true, SyncFiles = false }
                }
            }
        };

        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        var cloud = new CloudSaveService(config, new BackupService(Path.Combine(_tempDir, "backups"), logger), logger);
        var report = await cloud.BackupAppAsync(814380, "Sekiro");

        Assert.True(report.Succeeded);
        Assert.Single(report.IncludedFiles);
        Assert.Contains("UserGameStats_1000001_814380.bin", report.IncludedFiles[0]);
    }

    [Fact]
    public async Task NsfwFilter_HidesAdultContentByDefaultAndPrompts()
    {
        var config = new AppConfig { MaxRetries = 0, SteamPath = _tempDir };
        Assert.False(config.ShowNsfwContent);
        Assert.True(config.ShowUpdateToastNotifications);
        Assert.True(config.SearchDebounceMs >= 1000);

        Assert.False(NsfwFilterService.IsDescriptorNsfw([1, 2, 5]));
        Assert.True(NsfwFilterService.IsDescriptorNsfw([3]));
        Assert.True(NsfwFilterService.IsDescriptorNsfw([4, 5]));

        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        var cache = new CacheService(Path.Combine(_tempDir, "cache"));
        cache.UpsertCatalog([
            new GameResult { AppId = 777001, Title = "Normal Adventure Game", IsNsfw = false },
            new GameResult { AppId = 777002, Title = "Sample Hentai Visual Novel", IsNsfw = true }
        ]);

        using var http = new ResilientHttpClient(config, logger, new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var search = new SearchService(config, cache, http, logger);

        var hiddenOutcome = await search.SearchAsync("hentai");
        Assert.Empty(hiddenOutcome.Results);
        Assert.True(hiddenOutcome.QueryLooksNsfw);
        Assert.Equal(1, hiddenOutcome.FilteredNsfwCount);

        config.ShowNsfwContent = true;
        var shownOutcome = await search.SearchAsync("hentai");
        Assert.Single(shownOutcome.Results);
        Assert.Equal(777002, shownOutcome.Results[0].AppId);
    }

    [Fact]
    public void SearchService_ParsesCategoryItemsAndProvidesDescriptions()
    {
        var categories = SearchService.GetCuratedCategories();
        Assert.True(categories.Count >= 20);
        Assert.Contains(categories, c => c.IsNsfwCategory);
        Assert.All(categories, c =>
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Name));
            Assert.False(string.IsNullOrWhiteSpace(c.Description));
            if (!c.IsNsfwCategory)
                Assert.True(c.PreviewAppId > 0);
        });

        var config = new AppConfig();
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        var cache = new CacheService(Path.Combine(_tempDir, "cache"));
        using var http = new ResilientHttpClient(config, logger, new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var search = new SearchService(config, cache, http, logger);

        const string sampleCategoryJson = """
        {
          "items": [
            { "name": "Cyberpunk 2077", "logo": "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/1091500/capsule_sm_120.jpg" },
            { "name": "Elden Ring", "logo": "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/1245620/capsule_sm_120.jpg" }
          ]
        }
        """;

        var parsed = search.ParseSteamCategoryJson(Encoding.UTF8.GetBytes(sampleCategoryJson), "RPG");
        Assert.Equal(2, parsed.Count);
        Assert.Equal(1091500, parsed[0].AppId);
        Assert.Equal(1245620, parsed[1].AppId);
    }

    [Fact]
    public async Task SteamRepairService_DiagnosesAndFixesMisplacedLuaCorruptManifestAndAddAppId()
    {
        var steamDir = Path.Combine(_tempDir, "Steam");
        var stPluginDir = Path.Combine(steamDir, "config", "stplug-in");
        var depotDir = Path.Combine(steamDir, "depotcache");
        Directory.CreateDirectory(stPluginDir);
        Directory.CreateDirectory(depotDir);

        File.WriteAllText(Path.Combine(steamDir, "steam.exe"), "stub");
        File.WriteAllText(Path.Combine(steamDir, "hid.dll"), "stub");

        // 1. Misplaced valid lua inside depotcache
        File.WriteAllText(Path.Combine(depotDir, "3373670.lua"), "addappid(3373671, 0, \"abcd\")\n");
        // 2. Corrupt HTML manifest in depotcache
        File.WriteAllText(Path.Combine(depotDir, "111_222.manifest"), "<!DOCTYPE html>404</html>");
        // 3. Valid lua in stplug-in missing addappid(814380)
        File.WriteAllText(Path.Combine(stPluginDir, "814380.lua"), "addappid(814381, 1, \"abcd\")\n");

        var config = new AppConfig { SteamPath = steamDir, MaxRetries = 0 };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        using var http = new ResilientHttpClient(config, logger, new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var backups = new BackupService(Path.Combine(_tempDir, "backups"), logger);
        var repair = new SteamRepairService(config, http, backups, logger, Path.Combine(_tempDir, "downloads"));

        var preChecks = repair.Diagnose();
        Assert.Contains(preChecks, c => c.Name == "Misplaced Lua Files" && !c.Healthy);
        Assert.Contains(preChecks, c => c.Name == "Depot Manifest Headers" && !c.Healthy);
        Assert.Contains(preChecks, c => c.Name == "Lua Script Integrity" && !c.Healthy);

        var res = await repair.RepairSteamToolsArtifactsAsync();
        Assert.True(res.Succeeded);
        Assert.False(File.Exists(Path.Combine(depotDir, "3373670.lua")));
        Assert.True(File.Exists(Path.Combine(stPluginDir, "3373670.lua")));
        Assert.False(File.Exists(Path.Combine(depotDir, "111_222.manifest")));
        Assert.Contains("addappid(814380)", File.ReadAllText(Path.Combine(stPluginDir, "814380.lua")));

        var postChecks = repair.Diagnose();
        Assert.True(postChecks.First(c => c.Name == "Misplaced Lua Files").Healthy);
        Assert.True(postChecks.First(c => c.Name == "Depot Manifest Headers").Healthy);
        Assert.True(postChecks.First(c => c.Name == "Lua Script Integrity").Healthy);
    }

    [Fact]
    public async Task SearchService_FetchesAppDetailsAndFiltersNsfwTitlesLikeHuniePopAndVeronica()
    {
        var config = new AppConfig { MaxRetries = 0, SteamPath = _tempDir, ShowNsfwContent = false };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        var cache = new CacheService(Path.Combine(_tempDir, "cache"));

        var handler = new StubHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("storesearch"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"items":[{"id":5548000,"name":"A Secret Stay With : Veronica"},{"id":5601510,"name":"A Secret Stay With : Hana"}]}""")
                };
            }
            if (url.Contains("appdetails"))
            {
                var appId = url.Contains("5548000") ? "5548000" : "5601510";
                var json = $$"""
                {
                  "{{appId}}": {
                    "success": true,
                    "data": {
                      "name": "A Secret Stay With",
                      "required_age": 0,
                      "content_descriptors": {
                        "ids": [1, 3, 4, 5],
                        "notes": "The mature content is exclusively female nudity, except for the final sex scenes."
                      }
                    }
                  }
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new ResilientHttpClient(config, logger, handler);
        var metadata = new MetadataService(config, cache, http, logger);
        var search = new SearchService(config, cache, http, logger, metadata);

        // User searches "a secret with" with NSFW off -> MUST hide ALL NSFW titles (0 visible), while reporting FilteredNsfwCount == 2.
        var hiddenOutcome = await search.SearchAsync("a secret with");
        Assert.Empty(hiddenOutcome.Results);
        Assert.Equal(2, hiddenOutcome.FilteredNsfwCount);

        // Once user enables ShowNsfwContent, both titles appear.
        config.ShowNsfwContent = true;
        var shownOutcome = await search.SearchAsync("a secret with");
        Assert.Equal(2, shownOutcome.Results.Count);
    }

    [Fact]
    public async Task FeedbackService_SanitizesPathsAndPostsJson()
    {
        Assert.Equal(@"C:\Users\<USER>\Documents\test.log",
            FeedbackService.SanitizePaths(@"C:\Users\sampleuser\Documents\test.log"));

        var config = new AppConfig
        {
            SteamPath = _tempDir,
            FeedbackEndpointUrl = "https://feedback.example.invalid/submit"
        };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        string? capturedBody = null;

        var handler = new StubHandler(req =>
        {
            capturedBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent("""{"html_url":"https://github.com/KHILVANSH/STLoader/issues/1"}""")
            };
        });

        var feedback = new FeedbackService(config, logger, handler);
        var res = await feedback.SubmitAsync("feature", "Add X", "Please add X", includeDiagnostics: true);

        Assert.True(res.Succeeded);
        Assert.Equal("https://github.com/KHILVANSH/STLoader/issues/1", res.IssueUrl);
        Assert.Contains("Add X", capturedBody);
    }

    [Fact]
    public void HistoryService_RecordsDeduplicatesAndClears()
    {
        var history = new HistoryService(Path.Combine(_tempDir, "cache"));
        history.Record(new GameResult { AppId = 10, Title = "First" }, "Viewed");
        history.Record(new GameResult { AppId = 20, Title = "Second" }, "Loaded");
        history.Record(new GameResult { AppId = 10, Title = "First" }, "Unloaded");

        var list = history.GetHistory();
        Assert.Equal(2, list.Count);
        Assert.Equal(10, list[0].AppId);
        Assert.Equal("Unloaded", list[0].LastAction);

        history.Clear();
        Assert.Empty(history.GetHistory());
    }

    [Fact]
    public async Task SteamInstallerService_UnloadPreservesSharedManifestsAndBacksUp()
    {
        var steamDir = Path.Combine(_tempDir, "Steam");
        var stPluginDir = Path.Combine(steamDir, "config", "stplug-in");
        var depotDir = Path.Combine(steamDir, "depotcache");
        Directory.CreateDirectory(stPluginDir);
        Directory.CreateDirectory(depotDir);

        File.WriteAllText(Path.Combine(stPluginDir, "814380.lua"),
            "addappid(814380)\nsetManifestid(814381,\"111\")\nsetManifestid(228990,\"222\")\n");
        File.WriteAllText(Path.Combine(stPluginDir, "999999.lua"),
            "addappid(999999)\nsetManifestid(228990,\"222\")\n");

        File.WriteAllBytes(Path.Combine(depotDir, "814381_111.manifest"), [0xD0, 0x17, 0xF6, 0x71]);
        File.WriteAllBytes(Path.Combine(depotDir, "228990_222.manifest"), [0xD0, 0x17, 0xF6, 0x71]);

        var config = new AppConfig { SteamPath = steamDir };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        var cacheDir = Path.Combine(_tempDir, "cache");
        var cache = new CacheService(cacheDir);
        using var http = new ResilientHttpClient(config, logger, new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var artifacts = new ArtifactService(config, cache, http, logger, Path.Combine(_tempDir, "downloads"));
        var backups = new BackupService(Path.Combine(_tempDir, "backups"), logger);
        var installer = new SteamInstallerService(config, artifacts, backups, logger, cacheDir);

        var res = await installer.UnloadAsync(new GameResult { AppId = 814380, Title = "Sekiro" },
            new Progress<InstallStepProgress>(_ => { }));

        Assert.True(res.Succeeded);
        Assert.False(File.Exists(Path.Combine(stPluginDir, "814380.lua")));
        Assert.False(File.Exists(Path.Combine(depotDir, "814381_111.manifest")));
        Assert.True(File.Exists(Path.Combine(depotDir, "228990_222.manifest")));
        Assert.Equal(2, res.BackedUpFiles.Count);
    }

    [Fact]
    public async Task CloudSaveService_BacksUpAndRestoresSavesAndAchievements()
    {
        var steamDir = Path.Combine(_tempDir, "Steam");
        var cloudRoot = Path.Combine(_tempDir, "CloudDrive");
        Directory.CreateDirectory(cloudRoot);

        var saveDir = Path.Combine(steamDir, "userdata", "1000001", "814380", "remote");
        var statsDir = Path.Combine(steamDir, "appcache", "stats");
        Directory.CreateDirectory(saveDir);
        Directory.CreateDirectory(statsDir);

        var saveFile = Path.Combine(saveDir, "slot0.sl2");
        var achFile = Path.Combine(statsDir, "UserGameStats_1000001_814380.bin");
        File.WriteAllText(saveFile, "save-payload-v1");
        File.WriteAllBytes(achFile, [1, 2, 3, 4]);

        var config = new AppConfig
        {
            SteamPath = steamDir,
            CloudBackup = new CloudBackupConfig { SyncFolder = cloudRoot }
        };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        var backups = new BackupService(Path.Combine(_tempDir, "backups"), logger);
        var cloud = new CloudSaveService(config, backups, logger);

        var backupReport = await cloud.BackupAppAsync(814380, "Sekiro");
        Assert.True(backupReport.Succeeded);
        Assert.Equal(2, backupReport.IncludedFiles.Count);
        Assert.True(File.Exists(backupReport.ArchivePath));

        // Simulate Steam reinstall wiping userdata & stats.
        Directory.Delete(Path.Combine(steamDir, "userdata"), recursive: true);
        Directory.Delete(statsDir, recursive: true);

        var restoreReport = await cloud.RestoreAppAsync(814380);
        Assert.True(restoreReport.Succeeded);
        Assert.Equal("save-payload-v1", File.ReadAllText(saveFile));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(achFile));
    }

    [Fact]
    public void SteamRepairService_TreatsSharedRedistDepotsAsNonBlockingAndDeduplicates()
    {
        Assert.True(SteamRepairService.IsSharedRedistDepot("228987"));
        Assert.True(SteamRepairService.IsSharedRedistDepot("228988"));
        Assert.True(SteamRepairService.IsSharedRedistDepot("228989"));
        Assert.False(SteamRepairService.IsSharedRedistDepot("814381"));

        var steamDir = Path.Combine(_tempDir, "SteamRedist");
        var stPluginDir = Path.Combine(steamDir, "config", "stplug-in");
        var depotDir = Path.Combine(steamDir, "depotcache");
        Directory.CreateDirectory(stPluginDir);
        Directory.CreateDirectory(depotDir);
        File.WriteAllText(Path.Combine(steamDir, "steam.exe"), "stub");
        File.WriteAllText(Path.Combine(steamDir, "hid.dll"), "stub");

        File.WriteAllText(Path.Combine(stPluginDir, "814380.lua"),
            "addappid(814380)\nsetManifestid(814381,\"111\")\nsetManifestid(228988,\"6645201662696499616\")\n");
        File.WriteAllText(Path.Combine(stPluginDir, "999999.lua"),
            "addappid(999999)\nsetManifestid(228988,\"6645201662696499616\")\nsetManifestid(228989,\"3514306556860204959\")\n");
        File.WriteAllBytes(Path.Combine(depotDir, "814381_111.manifest"), [0xD0, 0x17, 0xF6, 0x71]);

        var config = new AppConfig { SteamPath = steamDir, MaxRetries = 0 };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        using var http = new ResilientHttpClient(config, logger, new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var repair = new SteamRepairService(config, http, new BackupService(Path.Combine(_tempDir, "backups"), logger), logger, Path.Combine(_tempDir, "downloads"));

        var checks = repair.Diagnose();
        var mfCheck = checks.First(c => c.Name == "Manifest References");
        Assert.True(mfCheck.Healthy);
        Assert.Contains("2 shared Steamworks redist", mfCheck.Detail);
    }

    [Fact]
    public async Task SearchService_CategoryPaginationAndTrulyRandomSort()
    {
        var config = new AppConfig { MaxRetries = 0, SteamPath = _tempDir, ShowNsfwContent = false };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        var cache = new CacheService(Path.Combine(_tempDir, "cache"));

        var handler = new StubHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("start=24"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"items":[{"name":"Page2 Game","logo":"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/222222/capsule.jpg"}]}""")
                };
            }
            if (url.Contains("tags=1667"))
            {
                var arr = string.Join(",", Enumerable.Range(1000, 24).Select(i =>
                    $$"""{"name":"Game {{i}}","logo":"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{{i}}/capsule.jpg"}"""));
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"items":[{{arr}}]}""")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new ResilientHttpClient(config, logger, handler);
        var search = new SearchService(config, cache, http, logger);

        // NSFW category must block & signal when ShowNsfwContent is off.
        var nsfwCat = SearchService.GetCuratedCategories().First(c => c.IsNsfwCategory);
        var nsfwBlocked = await search.SearchByCategoryAsync(nsfwCat, SortMode.Relevance, 0, 24);
        Assert.Empty(nsfwBlocked.Results);
        Assert.True(nsfwBlocked.QueryLooksNsfw);

        // Regular category supports Load More pagination.
        var horrorCat = SearchService.GetCuratedCategories().First(c => c.TagId == 1667);
        var page1 = await search.SearchByCategoryAsync(horrorCat, SortMode.Relevance, 0, 24);
        Assert.Equal(24, page1.Results.Count);
        Assert.True(page1.HasMore);

        var page2 = await search.SearchByCategoryAsync(horrorCat, SortMode.Relevance, 24, 24);
        Assert.Single(page2.Results);
        Assert.Equal(222222, page2.Results[0].AppId);

        // Random shuffle produces distinct orderings over repeated draws.
        var s1 = search.SortResults(page1.Results, SortMode.Random).Select(r => r.AppId).ToArray();
        var s2 = search.SortResults(page1.Results, SortMode.Random).Select(r => r.AppId).ToArray();
        Assert.False(s1.SequenceEqual(s2));
    }

    [Fact]
    public void GameItemViewModel_OffloadPosterSetsSkeletonState()
    {
        var item = new STLoader.ViewModels.GameItemViewModel(new GameResult { AppId = 1091500, Title = "Cyberpunk 2077" });
        Assert.False(item.IsOffloadedSkeleton);
        Assert.True(item.ShowTextPlaceholder);

        item.OffloadPoster();
        Assert.True(item.IsOffloadedSkeleton);
        Assert.False(item.HasPoster);
        Assert.False(item.ShowTextPlaceholder);
    }

    [Fact]
    public async Task SearchService_NsfwCategoriesExcludeMainstreamSfwAndKeepOnlyVerifiedAdultTitles()
    {
        var config = new AppConfig { MaxRetries = 0, SteamPath = _tempDir, ShowNsfwContent = true };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        var cache = new CacheService(Path.Combine(_tempDir, "cache"));

        // Seed non-NSFW catalog items to prove NSFW category NEVER falls back or leaks random SFW games.
        cache.UpsertCatalog([new GameResult { AppId = 1174180, Title = "Red Dead Redemption 2", IsNsfw = false }]);

        var handler = new StubHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("search/results"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                    {
                      "items": [
                        { "name": "Red Dead Redemption 2", "logo": "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/1174180/capsule.jpg" },
                        { "name": "Baldur's Gate 3", "logo": "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/1086940/capsule.jpg" },
                        { "name": "HuniePop", "logo": "https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/339800/capsule.jpg" }
                      ]
                    }
                    """)
                };
            }
            if (url.Contains("appdetails") && url.Contains("1086940"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"1086940":{"success":true,"data":{"name":"Baldur's Gate 3","required_age":18,"content_descriptors":{"ids":[1,2,5],"notes":"Contains General Mature Content, and may include Nudity or Sexual Content."}}}}""")
                };
            }
            if (url.Contains("appdetails") && url.Contains("339800"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"339800":{"success":true,"data":{"name":"HuniePop","required_age":0,"content_descriptors":{"ids":[1,3,4,5],"notes":"Contains adult content including frequent nudity and sexual scenes."}}}}""")
                };
            }
            if (url.Contains("appdetails") && url.Contains("1174180"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"1174180":{"success":true,"data":{"name":"Red Dead Redemption 2","required_age":0,"content_descriptors":{"ids":[5],"notes":""}}}}""")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new ResilientHttpClient(config, logger, handler);
        var metadata = new MetadataService(config, cache, http, logger);
        var search = new SearchService(config, cache, http, logger, metadata);

        var nsfwCat = SearchService.GetCuratedCategories().First(c => c.TagId == 12095);
        var outcome = await search.SearchByCategoryAsync(nsfwCat, SortMode.Relevance, 0, 24);

        Assert.Single(outcome.Results);
        Assert.Equal(339800, outcome.Results[0].AppId);
    }

    [Fact]
    public void CrashLogService_WritesSanitizedStandaloneCrashLogAndAppendsDailyLog()
    {
        var cfg = new ConfigService(Path.Combine(_tempDir, "config.json"));
        cfg.LoadOrCreate();

        var ex = new InvalidOperationException(@"Failure reading C:\Users\realperson\Desktop\secret.lua");
        var artifact = CrashLogService.WriteCrashReport(ex, "UI", cfg);

        Assert.True(File.Exists(artifact.FilePath));
        Assert.Contains("crashlogs", artifact.DirectoryPath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"C:\Users\<USER>\Desktop\secret.lua", artifact.SanitizedReport);
        Assert.DoesNotContain("realperson", artifact.SanitizedReport);
        Assert.Contains("InvalidOperationException", artifact.SanitizedReport);
    }

    [Fact]
    public async Task FeedbackService_RetriesTransient500SurfacesServerErrorAndQueuesOffline()
    {
        var config = new AppConfig { SteamPath = _tempDir, FeedbackEndpointUrl = "https://feedback.example.invalid/submit" };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        var queueDir = Path.Combine(_tempDir, "queue");

        // 1. Forced 500 twice then 201 Created -> retries and succeeds without queuing.
        var attempts = 0;
        var retryHandler = new StubHandler(_ =>
        {
            attempts++;
            return attempts < 3
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("Temporary worker glitch") }
                : new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("""{"html_url":"https://github.com/KHILVANSH/STLoader/issues/99"}""") };
        });

        var svcRetry = new FeedbackService(config, logger, retryHandler, queueDir, (_, _) => Task.CompletedTask);
        var okRes = await svcRetry.SubmitAsync("bug", "Retry test", "Details", includeDiagnostics: false);
        Assert.True(okRes.Succeeded);
        Assert.Equal(3, attempts);
        Assert.Equal(0, svcRetry.GetPendingQueueCount());

        // 2. Persistent 500 -> surfaces exact server text and queues offline, then FlushQueue sends once server recovers.
        var recover = false;
        var queueHandler = new StubHandler(_ => recover
            ? new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("""{"html_url":"https://github.com/KHILVANSH/STLoader/issues/100"}""") }
            : new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("Server missing GITHUB_TOKEN secret") });

        var svcQueue = new FeedbackService(config, logger, queueHandler, queueDir, (_, _) => Task.CompletedTask);
        var failRes = await svcQueue.SubmitAsync("bug", new string('A', 200), "Body", includeDiagnostics: false);
        Assert.False(failRes.Succeeded);
        Assert.True(failRes.QueuedOffline);
        Assert.Contains("HTTP 500: Server missing GITHUB_TOKEN secret", failRes.Message);
        Assert.Equal(1, svcQueue.GetPendingQueueCount());

        recover = true;
        var (sent, remaining, _) = await svcQueue.FlushQueueAsync();
        Assert.Equal(1, sent);
        Assert.Equal(0, remaining);
        Assert.Equal(0, svcQueue.GetPendingQueueCount());
    }

    [Fact]
    public void NavigationHistory_SupportsBackForwardBoundsAndFlatHeapOver100Cycles()
    {
        // Exercise 100 tab/panel navigation transitions via Dispatcher-less MainViewModel state checks if STA is needed,
        // or run on an STA thread with Application resources initialized.
        Exception? threadEx = null;
        var t = new Thread(() =>
        {
            try
            {
                using var vm = new STLoader.ViewModels.MainViewModel();
                Assert.False(vm.CanNavigateBack);
                Assert.False(vm.CanNavigateForward);
                Assert.False(vm.NavigateBack());
                Assert.False(vm.NavigateForward());

                vm.ActiveTab = ViewTabMode.Categories;
                vm.ActiveTab = ViewTabMode.History;
                vm.ActiveTab = ViewTabMode.Settings;
                Assert.True(vm.CanNavigateBack);

                Assert.True(vm.NavigateBack());
                Assert.Equal(ViewTabMode.History, vm.ActiveTab);
                Assert.True(vm.CanNavigateForward);

                Assert.True(vm.NavigateBack());
                Assert.Equal(ViewTabMode.Categories, vm.ActiveTab);

                Assert.True(vm.NavigateForward());
                Assert.Equal(ViewTabMode.History, vm.ActiveTab);

                GC.Collect();
                GC.WaitForPendingFinalizers();
                var baseMem = GC.GetTotalMemory(true);

                for (var i = 0; i < 100; i++)
                {
                    vm.ActiveTab = (i % 4) switch
                    {
                        0 => ViewTabMode.Search,
                        1 => ViewTabMode.Categories,
                        2 => ViewTabMode.History,
                        _ => ViewTabMode.Loaded
                    };
                }

                GC.Collect();
                GC.WaitForPendingFinalizers();
                var afterMem = GC.GetTotalMemory(true);
                // Heap stays strictly bounded across 100 navigation cycles.
                Assert.True(afterMem <= Math.Max(baseMem * 1.25, baseMem + 2_000_000));
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(threadEx);
    }

    [Fact]
    public void ConfigService_CreatesDocumentsTreeMigratesIdempotentlyAndSetsCloudDefaults()
    {
        var legacyDir = Path.Combine(_tempDir, "legacy");
        var docsDir = Path.Combine(_tempDir, "docs", "STLoader");
        Directory.CreateDirectory(Path.Combine(legacyDir, "downloads"));
        Directory.CreateDirectory(Path.Combine(legacyDir, "logs"));
        File.WriteAllText(Path.Combine(legacyDir, "downloads", "814380.lua"), "addappid(814380)\n");
        File.WriteAllText(Path.Combine(legacyDir, "logs", "old.log"), "old-entry");

        var cfgSvc = new ConfigService(legacyDir, docsDir);
        var cfg = cfgSvc.LoadOrCreate();

        foreach (var sub in ConfigService.WorkspaceSubfolders)
            Assert.True(Directory.Exists(Path.Combine(docsDir, sub)));

        Assert.True(File.Exists(Path.Combine(docsDir, "lua-scripts", "814380.lua")));
        Assert.True(File.Exists(Path.Combine(docsDir, "logs", "old.log")));
        Assert.Equal("lua-scripts", cfg.DownloadDir);
        Assert.Equal(Path.Combine(docsDir, "cloud-saves"), cfg.CloudBackup.SyncFolder);

        // Second migration pass changes nothing (returns 0 files copied).
        Assert.Equal(0, ConfigService.MigrateLegacyDataIdempotently(legacyDir, docsDir));
    }

    [Fact]
    public async Task SteamRepairService_DetectsSeveritiesDryRunPreservesDiskAndSafeFixRepairs()
    {
        var steamDir = Path.Combine(_tempDir, "SteamP5");
        var stPluginDir = Path.Combine(steamDir, "config", "stplug-in");
        var depotDir = Path.Combine(steamDir, "depotcache");
        var steamApps = Path.Combine(steamDir, "steamapps");
        Directory.CreateDirectory(stPluginDir);
        Directory.CreateDirectory(depotDir);
        Directory.CreateDirectory(steamApps);

        File.WriteAllText(Path.Combine(steamDir, "steam.exe"), "stub");
        File.WriteAllText(Path.Combine(steamDir, "hid.dll"), "stub");

        // Breakage 1: misplaced .lua in depotcache
        var misplacedPath = Path.Combine(depotDir, "1091500.lua");
        File.WriteAllText(misplacedPath, "addappid(1091500)\n");
        // Breakage 2: BootStrapperInhibitAll in steam.cfg
        var steamCfgPath = Path.Combine(steamDir, "steam.cfg");
        File.WriteAllText(steamCfgPath, "BootStrapperInhibitAll=enable\nVerboseLogging=1\n");
        // Breakage 3: absent depot content folder referenced in appmanifest + corrupt VDF syntax
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_12345.acf"), "\"AppState\" { \"installdir\" \"MissingGameDir\" }");
        File.WriteAllText(Path.Combine(steamDir, "config", "config.vdf"), "\"InstallConfigStore\" { \"unclosed\" ");

        var config = new AppConfig { SteamPath = steamDir, MaxRetries = 0 };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        using var http = new ResilientHttpClient(config, logger, new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var repair = new SteamRepairService(config, http, new BackupService(Path.Combine(_tempDir, "backups"), logger), logger, Path.Combine(_tempDir, "downloads"));

        var checks = repair.Diagnose();
        Assert.Contains(checks, c => c.Name == "Absent Depot Content" && !c.Healthy && c.Severity == DiagnosticSeverity.Warning);
        Assert.Contains(checks, c => c.Name == "Corrupt Steam Configs (VDF)" && !c.Healthy && c.Severity == DiagnosticSeverity.Critical);

        // Dry run must NOT mutate disk.
        var dryRes = await repair.RepairSteamToolsArtifactsAsync(CancellationToken.None, dryRun: true);
        Assert.True(dryRes.Succeeded);
        Assert.Contains("[DRY-RUN]", dryRes.Summary);
        Assert.True(File.Exists(misplacedPath));
        Assert.Contains("BootStrapperInhibitAll", File.ReadAllText(steamCfgPath));

        // Safe fix mutates and resolves both misplaced lua & steam.cfg flag.
        var fixRes = await repair.RepairSteamToolsArtifactsAsync(CancellationToken.None, dryRun: false);
        Assert.True(fixRes.Succeeded);
        Assert.False(File.Exists(misplacedPath));
        Assert.True(File.Exists(Path.Combine(stPluginDir, "1091500.lua")));
        Assert.DoesNotContain("BootStrapperInhibitAll", File.ReadAllText(steamCfgPath));
    }

    [Fact]
    public void SettingsOverhaul_HidesGlobalChromeAndPersistsSubAreaAndBackgroundStyle()
    {
        Exception? threadEx = null;
        var t = new Thread(() =>
        {
            try
            {
                using var vm = new STLoader.ViewModels.MainViewModel();
                Assert.True(vm.ShowGlobalChrome);

                vm.ActiveTab = ViewTabMode.Settings;
                Assert.False(vm.ShowGlobalChrome);

                vm.SelectedSettingsSection = "Repair";
                Assert.True(vm.IsSettingsRepair);

                vm.SelectedBackgroundStyle = "Aurora";
                Assert.True(vm.IsBgAurora);

                vm.ExitSettingsView();
                Assert.True(vm.ShowGlobalChrome);
                Assert.NotEqual(ViewTabMode.Settings, vm.ActiveTab);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(threadEx);
    }

    [Fact]
    public async Task BuiltInEngine_ParsesLuaStagesWithoutStPluginUnloadsCleanlyAndSupportsFallbackToggle()
    {
        var luaText = """
            addappid(1091500)
            addappid(1091501, 1, "aabbccddeeff00112233445566778899aabbccddeeff00112233445566778899")
            setManifestid(1091501, "9876543210", 12345)
            """;

        var parsed = LuaScriptParser.Parse(luaText);
        Assert.Equal(2, parsed.Apps.Count);
        Assert.Equal("aabbccddeeff00112233445566778899aabbccddeeff00112233445566778899", parsed.Apps[1].DecryptionKeyHex);
        Assert.Single(parsed.Manifests);
        Assert.Equal(1091501, parsed.Manifests[0].DepotId);
        Assert.Equal("9876543210", parsed.Manifests[0].ManifestId);

        var steamDir = Path.Combine(_tempDir, "SteamP6");
        var docsLuaDir = Path.Combine(_tempDir, "DocsLua");
        var depotDir = Path.Combine(steamDir, "depotcache");
        var pluginDir = Path.Combine(steamDir, "config", "stplug-in");
        Directory.CreateDirectory(depotDir);

        var config = new AppConfig
        {
            SteamPath = steamDir,
            InjectionMode = InjectionEngineMode.BuiltInPrimary,
            SourceUrls = new SourceUrlConfig
            {
                ManifestHubRawBase = "https://raw.example.invalid/{appId}/",
                ArtifactZips = []
            }
        };

        var handler = new StubHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.EndsWith("1091500.lua"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(luaText) };
            if (url.EndsWith("1091501_9876543210.manifest"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xD0, 0x17, 0xF6, 0x71, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var logger = new AppLogger(Path.Combine(_tempDir, "logs"));
        var cacheDir = Path.Combine(_tempDir, "cache");
        var cache = new CacheService(cacheDir);
        using var http = new ResilientHttpClient(config, logger, handler);
        var artifacts = new ArtifactService(config, cache, http, logger, docsLuaDir);
        var backups = new BackupService(Path.Combine(_tempDir, "backups"), logger);
        var installer = new SteamInstallerService(config, artifacts, backups, logger, cacheDir, docsLuaDir);

        // 1. Primary Built-in mode MUST stage Lua inside docsLuaDir + manifest in depotcache without touching config\stplug-in.
        var resPrimary = await installer.InstallAsync(new GameResult { AppId = 1091500, Title = "Cyberpunk 2077" },
            new Progress<InstallStepProgress>(_ => { }));
        Assert.True(resPrimary.Succeeded);
        Assert.True(File.Exists(Path.Combine(docsLuaDir, "1091500.lua")));
        Assert.False(Directory.Exists(pluginDir));
        Assert.True(File.Exists(Path.Combine(depotDir, "1091501_9876543210.manifest")));

        // 2. Unload removes both Lua & unshared manifest cleanly.
        var unloadPrimary = await installer.UnloadAsync(new GameResult { AppId = 1091500, Title = "Cyberpunk 2077" },
            new Progress<InstallStepProgress>(_ => { }));
        Assert.True(unloadPrimary.Succeeded);
        Assert.False(File.Exists(Path.Combine(docsLuaDir, "1091500.lua")));
        Assert.False(File.Exists(Path.Combine(depotDir, "1091501_9876543210.manifest")));

        // Default fresh config has external SteamTools compatibility fallback enabled by default.
        Assert.Equal(InjectionEngineMode.SteamToolsFallback, new AppConfig().InjectionMode);

        // 3. Fallback toggle switches target to config\stplug-in\1091500.lua.
        config.InjectionMode = InjectionEngineMode.SteamToolsFallback;
        var resFallback = await installer.InstallAsync(new GameResult { AppId = 1091500, Title = "Cyberpunk 2077" },
            new Progress<InstallStepProgress>(_ => { }));
        Assert.True(resFallback.Succeeded);
        Assert.True(File.Exists(Path.Combine(pluginDir, "1091500.lua")));
    }

    [Fact]
    public void MainWindow_RendersAndAttachesTwoWayBindingsWithoutDispatcherErrors()
    {
        Exception? threadEx = null;
        Exception? dispatcherEx = null;

        var t = new Thread(() =>
        {
            var disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            void OnUnhandled(object s, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
            {
                dispatcherEx = e.Exception;
                e.Handled = true;
            }

            disp.UnhandledException += OnUnhandled;
            STLoader.Views.MainWindow? win = null;
            try
            {
                if (System.Windows.Application.Current is null)
                {
                    var app = new STLoader.App
                    {
                        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown
                    };
                    System.Windows.Application.LoadComponent(app, new Uri("/STLoader;component/App.xaml", UriKind.Relative));
                }

                ThemeService.ApplyTheme(ThemePreference.Dark);
                win = new STLoader.Views.MainWindow
                {
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Width = 900,
                    Height = 600
                };
                win.Show();

                // Pump layout & data-binding passes to exercise every TwoWay/OneWay binding including IsSettings*.
                disp.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);

                if (win.DataContext is STLoader.ViewModels.MainViewModel vm)
                {
                    vm.IsSettingsRepair = true;
                    Assert.Equal("Repair", vm.SelectedSettingsSection);
                    Assert.True(vm.IsSettingsRepair);

                    vm.IsSettingsNetwork = true;
                    Assert.Equal("Network", vm.SelectedSettingsSection);
                    Assert.True(vm.IsSettingsNetwork);

                    vm.IsSettingsGeneral = true;
                    Assert.Equal("General", vm.SelectedSettingsSection);
                    Assert.True(vm.IsSettingsGeneral);

                    // P4: Exercise all 14 background themes (all 12 new themes + Waves/Static) in Dark & Light modes + previews.
                    var bgHost = Assert.IsType<STLoader.Controls.AnimatedBackgroundHost>(win.FindName("MainBackgroundHost"));
                    Assert.Equal(14, BackgroundThemeCatalog.All.Count);
                    Assert.Equal(14, vm.BackgroundThemes.Count);

                    vm.IsSettingsAppearance = true;
                    vm.ActiveTab = ViewTabMode.Settings;
                    Assert.False(vm.IsWindowBlurredOrHidden);
                    bgHost.ForceReducedMotionOverride = false;
                    vm.IsWindowBlurredOrHidden = false;
                    bgHost.UpdatePlaybackState();

                    foreach (var def in BackgroundThemeCatalog.All)
                    {
                        vm.SelectedBackgroundStyle = def.Key;
                        disp.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                        Assert.Equal(def.IsAnimated ? 1 : 0, bgHost.ActiveStoryboardCount);
                        if (def.IsAnimated)
                            Assert.True(bgHost.IsAnimationActive, $"Expected animation active for {def.Key}");
                        else
                            Assert.False(bgHost.IsAnimationActive);
                    }

                    // Verify blur/hide pauses cleanly and resume restarts cleanly.
                    vm.SelectedBackgroundStyle = "Bokeh";
                    disp.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                    Assert.True(bgHost.IsAnimationActive);

                    vm.IsWindowBlurredOrHidden = true;
                    disp.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                    Assert.False(bgHost.IsAnimationActive);
                    Assert.True(vm.ArePreviewAnimationsPaused);

                    vm.IsWindowBlurredOrHidden = false;
                    disp.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                    Assert.True(bgHost.IsAnimationActive);
                    Assert.False(vm.ArePreviewAnimationsPaused);

                    // Verify reduced-motion holds a static frame while keeping scene geometry in visual tree.
                    bgHost.ForceReducedMotionOverride = true;
                    disp.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                    Assert.False(bgHost.IsAnimationActive);
                    Assert.True(bgHost.Children.Count > 0);
                    bgHost.ForceReducedMotionOverride = null;

                    // Render all themes cleanly in Light theme as well.
                    ThemeService.ApplyTheme(ThemePreference.Light);
                    foreach (var def in BackgroundThemeCatalog.All)
                    {
                        vm.SelectedBackgroundStyle = def.Key;
                        disp.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                    }

                    // Verify timed update toast countdown bar, hover pause, and auto-dismiss.
                    vm.TriggerUpdateToast("NEW UPDATE AVAILABLE", "Update available: v9.9.9", durationSeconds: 2.0, autoDismiss: true);
                    disp.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                    Assert.True(vm.IsUpdateToastVisible);
                    Assert.InRange(vm.UpdateToastRemainingFraction, 0.95, 1.0);

                    vm.IsUpdateToastHovered = true;
                    vm.TickUpdateToast(1.0);
                    Assert.True(vm.IsUpdateToastVisible);
                    Assert.InRange(vm.UpdateToastRemainingFraction, 0.95, 1.0);

                    vm.IsUpdateToastHovered = false;
                    vm.TickUpdateToast(1.0);
                    Assert.True(vm.IsUpdateToastVisible);
                    Assert.InRange(vm.UpdateToastRemainingFraction, 0.45, 0.55);

                    vm.TickUpdateToast(1.2);
                    Assert.False(vm.IsUpdateToastVisible);
                    Assert.Equal(0.0, vm.UpdateToastRemainingFraction, 2);

                    // Verify monitor refresh rate helper bounds & clean non-technical UI text.
                    var cappedHz = ThemeService.GetDisplayRefreshRateCapped();
                    Assert.InRange(cappedHz, 30, 90);
                    Assert.DoesNotContain("fps", vm.ActiveBackgroundDisplay, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("CPU", vm.ActiveBackgroundDisplay, StringComparison.OrdinalIgnoreCase);

                    // Verify progress smoothing glides cleanly between discrete steps and resets immediately at 0.
                    vm.InstallProgressPercent = 60;
                    vm.UpdateDownloadPercent = 80;
                    Assert.True(vm.StepSmoothProgress(0.016));
                    Assert.InRange(vm.SmoothInstallProgressPercent, 1.0, 59.0);
                    Assert.InRange(vm.SmoothUpdateDownloadPercent, 1.0, 79.0);
                    vm.InstallProgressPercent = 0;
                    vm.UpdateDownloadPercent = 0;
                    Assert.Equal(0.0, vm.SmoothInstallProgressPercent);
                    Assert.Equal(0.0, vm.SmoothUpdateDownloadPercent);

                    // Restore Calm default Waves & General section cleanly.
                    vm.SelectedBackgroundStyle = "Waves";
                    vm.ExitSettingsView();
                    vm.IsSettingsGeneral = true;
                }

                disp.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);

                win.ForceCleanupBeforeExit();
                win.ForceCleanupBeforeExit();
                win.Close();
                win = null;
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                try { win?.Close(); } catch { }
                disp.UnhandledException -= OnUnhandled;
                try { disp.InvokeShutdown(); } catch { }
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();

        Assert.Null(threadEx);
        Assert.Null(dispatcherEx);
    }

    [Fact]
    public async Task UpdateService_SyncConfigFilesAsync_UpdatesSourceUrlsWithoutRestart()
    {
        var cfgPath = Path.Combine(_tempDir, "config.json");
        var cfgSvc = new ConfigService(cfgPath);
        var cfg = new AppConfig
        {
            UpdateRepo = "testowner/testrepo",
            SourceUrls = new SourceUrlConfig { ManifestHubRawBase = "https://old.invalid/{appId}/" }
        };

        var remoteJson = """
            {
              "SourceUrls": {
                "ManifestHubRawBase": "https://new-mirror.invalid/{appId}/",
                "SteamApiAppList": "https://api.steampowered.com/ISteamApps/GetAppList/v2/"
              }
            }
            """;

        var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.ToString().Contains("config.default.json"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(remoteJson) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var logger = new AppLogger(Path.Combine(_tempDir, "logs_upd_cfg"));
        using var http = new ResilientHttpClient(cfg, logger, handler);
        var updater = new UpdateService(cfg, http, logger);

        var (ok, msg) = await updater.SyncConfigFilesAsync(cfgSvc);
        Assert.True(ok, msg);
        Assert.Equal("https://new-mirror.invalid/{appId}/", cfg.SourceUrls.ManifestHubRawBase);

        var reloaded = cfgSvc.LoadOrCreate();
        Assert.Equal("https://new-mirror.invalid/{appId}/", reloaded.SourceUrls.ManifestHubRawBase);
    }

    [Fact]
    public async Task UpdateService_ApplySilentUpdateAsync_UsesFilePatchWhenUnpackedAndExeWhenSingleFile()
    {
        var patchZipPath = Path.Combine(_tempDir, "STLoader-patch.zip");
        using (var archive = ZipFile.Open(patchZipPath, ZipArchiveMode.Create))
        {
            var dllEntry = archive.CreateEntry("STLoader.dll");
            using (var w = new StreamWriter(dllEntry.Open())) w.Write("NEW_MANAGED_PAYLOAD_BYTES_" + new string('A', 256));

            var cfgEntry = archive.CreateEntry("config.default.json");
            using (var w = new StreamWriter(cfgEntry.Open())) w.Write("{\"VersionCheck\":\"1.5.1\"}");
        }
        var patchBytes = await File.ReadAllBytesAsync(patchZipPath);

        var fakeExeBytes = new byte[120_000];
        fakeExeBytes[0] = (byte)'M';
        fakeExeBytes[1] = (byte)'Z';

        var cfg = new AppConfig { UpdateRepo = "testowner/testrepo" };
        var handler = new StubHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.EndsWith("STLoader-patch.zip"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(patchBytes) };
            if (url.EndsWith("STLoader.exe"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fakeExeBytes) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var logger = new AppLogger(Path.Combine(_tempDir, "logs_upd_apply"));
        using var http = new ResilientHttpClient(cfg, logger, handler);
        var updater = new UpdateService(cfg, http, logger);

        var check = new UpdateCheckResult(
            Succeeded: true,
            UpdateAvailable: true,
            CurrentVersion: "1.5.0",
            LatestVersion: "v9.9.9",
            ReleaseUrl: "https://github.com/testowner/testrepo/releases/tag/v9.9.9",
            AssetDownloadUrl: "https://github.com/testowner/testrepo/releases/download/v9.9.9/STLoader.exe",
            Message: "Update available: v9.9.9",
            PatchZipDownloadUrl: "https://github.com/testowner/testrepo/releases/download/v9.9.9/STLoader-patch.zip");

        // 1. Unpacked folder (has STLoader.dll) => prefers file-only STLoader-patch.zip.
        var unpackedDir = Path.Combine(_tempDir, "unpacked_app");
        Directory.CreateDirectory(unpackedDir);
        await File.WriteAllTextAsync(Path.Combine(unpackedDir, "STLoader.dll"), "OLD_DLL");

        var patchResult = await updater.ApplySilentUpdateAsync(check, launchUpdaterProcess: false, targetAppDirOverride: unpackedDir);
        Assert.True(patchResult.Succeeded, patchResult.Message);
        Assert.True(patchResult.UsedFilePatch);
        Assert.StartsWith("NEW_MANAGED_PAYLOAD_BYTES", await File.ReadAllTextAsync(Path.Combine(unpackedDir, "STLoader.dll")));
        Assert.True(File.Exists(Path.Combine(unpackedDir, "config.default.json")));

        // 2. Single-file folder (no STLoader.dll) => uses silent streamed binary download + progress reporting.
        var singleDir = Path.Combine(_tempDir, "single_app");
        Directory.CreateDirectory(singleDir);
        double maxReportedPct = 0;
        var pctProgress = new Progress<double>(pct => { if (pct > maxReportedPct) maxReportedPct = pct; });

        var exeResult = await updater.ApplySilentUpdateAsync(
            check,
            launchUpdaterProcess: false,
            targetAppDirOverride: singleDir,
            percentProgress: pctProgress);
        Assert.True(exeResult.Succeeded, exeResult.Message);
        Assert.False(exeResult.UsedFilePatch);
        Assert.Equal(100.0, maxReportedPct);
        var writtenExe = await File.ReadAllBytesAsync(Path.Combine(singleDir, "STLoader.exe"));
        Assert.Equal((byte)'M', writtenExe[0]);
        Assert.Equal((byte)'Z', writtenExe[1]);
        Assert.Equal(120_000, writtenExe.Length);
    }

    [Fact]
    public void SteamClientRepairService_DiagnosesAndRepairsSteamUiDllStagingCachesAndConfigs()
    {
        static byte[] BuildFakePe(ushort machine)
        {
            var buf = new byte[256];
            buf[0] = (byte)'M';
            buf[1] = (byte)'Z';
            BitConverter.GetBytes(0x80).CopyTo(buf, 0x3C);
            buf[0x80] = (byte)'P';
            buf[0x81] = (byte)'E';
            BitConverter.GetBytes(machine).CopyTo(buf, 0x84);
            return buf;
        }

        var steamDir = Path.Combine(_tempDir, "SteamClientTest");
        var packageDir = Path.Combine(steamDir, "package");
        var pkgTmpDir = Path.Combine(packageDir, "tmp");
        var configDir = Path.Combine(steamDir, "config");
        var steamAppsDir = Path.Combine(steamDir, "steamapps");
        var downloadingDir = Path.Combine(steamAppsDir, "downloading");
        var shaderDir = Path.Combine(steamAppsDir, "shadercache");
        var htmlCacheDir = Path.Combine(configDir, "htmlcache");

        Directory.CreateDirectory(pkgTmpDir);
        Directory.CreateDirectory(downloadingDir);
        Directory.CreateDirectory(shaderDir);
        Directory.CreateDirectory(htmlCacheDir);

        // x64 steam.exe with mismatched x86 steamui.dll
        var exePath = Path.Combine(steamDir, "steam.exe");
        var uiPath = Path.Combine(steamDir, "steamui.dll");
        File.WriteAllBytes(exePath, BuildFakePe(0x8664));
        File.WriteAllBytes(uiPath, BuildFakePe(0x014C));

        Assert.Equal((ushort)0x8664, SteamClientRepairService.ReadPeMachineType(exePath));
        Assert.Equal((ushort)0x014C, SteamClientRepairService.ReadPeMachineType(uiPath));

        var badFile = Path.Combine(steamDir, "corrupt.dll");
        File.WriteAllText(badFile, "not a pe");
        Assert.Equal((ushort)0, SteamClientRepairService.ReadPeMachineType(badFile));

        // Seed .crash, package\beta, zero-byte package file, steam.cfg inhibit, download cache, ClientRegistry.blob, shader cache, corrupt loginusers.vdf with valid .bak
        File.WriteAllText(Path.Combine(steamDir, ".crash"), "crash");
        File.WriteAllText(Path.Combine(packageDir, "beta"), "publicbeta");
        File.WriteAllBytes(Path.Combine(packageDir, "empty.zip"), []);
        File.WriteAllText(Path.Combine(steamDir, "steam.cfg"), "BootStrapperInhibitAll=enable\n");
        File.WriteAllText(Path.Combine(downloadingDir, "partial.bin"), "part");
        File.WriteAllText(Path.Combine(steamDir, "ClientRegistry.blob"), "old");
        File.WriteAllText(Path.Combine(shaderDir, "shader.cache"), "cache");
        File.WriteAllText(Path.Combine(htmlCacheDir, "index"), "html");
        File.WriteAllText(Path.Combine(steamAppsDir, "libraryfolders.vdf"), "\"libraryfolders\" { \"0\" { \"path\" \"Z:\\\\DoesNotExist12345\" } }");

        var loginUsers = Path.Combine(configDir, "loginusers.vdf");
        File.WriteAllText(loginUsers, "\"users\" { \"broken\"");
        File.WriteAllText(loginUsers + ".bak", "\"users\" { \"ok\" \"1\" }");

        var config = new AppConfig { SteamPath = steamDir, MaxRetries = 0 };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs_client_repair"));
        var backups = new BackupService(Path.Combine(_tempDir, "backups_client_repair"), logger);
        var client = new SteamClientRepairService(config, backups, logger, root => [root]);

        var checks = client.DiagnoseClient(steamDir);
        Assert.Contains(checks, c => c.Name == "Core Client Binaries" && !c.Healthy && c.Severity == DiagnosticSeverity.Critical && c.Detail.Contains("arch mismatch"));
        Assert.Contains(checks, c => c.Name == "Unclean Shutdown Marker" && !c.Healthy);
        Assert.Contains(checks, c => c.Name == "Update Staging (package)" && !c.Healthy);
        Assert.Contains(checks, c => c.Name == "Login & AppManifest Syntax" && !c.Healthy && c.Detail.Contains("loginusers.vdf"));
        Assert.Contains(checks, c => c.Name == "Steam Library Folders" && !c.Healthy);
        Assert.Contains(checks, c => c.Name == "Download & Temp Caches" && !c.Healthy);

        var uiFix = client.RepairSteamStartupAndUiDll(forceCoreRedownload: false, relaunchSteam: false);
        Assert.True(uiFix.Succeeded);
        Assert.False(File.Exists(uiPath));
        Assert.False(File.Exists(Path.Combine(steamDir, ".crash")));
        Assert.False(File.Exists(Path.Combine(packageDir, "beta")));
        Assert.False(Directory.Exists(pkgTmpDir));
        Assert.False(File.Exists(Path.Combine(packageDir, "empty.zip")));
        Assert.False(File.Exists(Path.Combine(steamDir, "steam.cfg")));

        var cfgFix = client.RepairCorruptConfigsAndCrashes();
        Assert.True(cfgFix.Succeeded);
        Assert.Equal("\"users\" { \"ok\" \"1\" }", File.ReadAllText(loginUsers));

        var dlFix = client.ClearSteamDownloadCache(stopSteamFirst: false);
        Assert.True(dlFix.Succeeded);
        Assert.Empty(Directory.GetFiles(downloadingDir));
        Assert.False(File.Exists(Path.Combine(steamDir, "ClientRegistry.blob")));

        var webFix = client.ClearWebAndShaderCache(stopSteamFirst: false);
        Assert.True(webFix.Succeeded);
        Assert.False(Directory.Exists(htmlCacheDir));
        Assert.Empty(Directory.GetFiles(shaderDir));
    }

    [Fact]
    public void SteamClientRepairService_DetectsAndDisablesNonValveSystemDllOverrides()
    {
        var steamDir = Path.Combine(_tempDir, "SteamOverrideTest");
        var packageDir = Path.Combine(steamDir, "package");
        Directory.CreateDirectory(packageDir);

        File.WriteAllText(Path.Combine(steamDir, "steam.exe"), "stub");
        File.WriteAllText(Path.Combine(steamDir, "dwmapi.dll"), "proxy");
        File.WriteAllText(Path.Combine(steamDir, "xinput1_4.dll"), "proxy");
        File.WriteAllText(Path.Combine(steamDir, "version.dll"), "official-in-manifest");
        File.WriteAllText(Path.Combine(steamDir, "hid.dll"), "keep-me");
        File.WriteAllText(Path.Combine(packageDir, "steam_client_win64.installed"),
            "steam.exe,10;1;1\nSteamUI.dll,20;1;1\nversion.dll,30;1;1\n");

        var config = new AppConfig { SteamPath = steamDir, MaxRetries = 0 };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs_override_repair"));
        var backups = new BackupService(Path.Combine(_tempDir, "backups_override_repair"), logger);
        var client = new SteamClientRepairService(config, backups, logger, root => [root]);

        var checks = client.DiagnoseClient(steamDir);
        var overrideCheck = checks.First(c => c.Name == "System DLL Overrides");
        Assert.False(overrideCheck.Healthy);
        Assert.Equal(DiagnosticSeverity.Critical, overrideCheck.Severity);
        Assert.Contains("dwmapi.dll", overrideCheck.Detail);
        Assert.Contains("xinput1_4.dll", overrideCheck.Detail);
        Assert.DoesNotContain("version.dll", overrideCheck.Detail);
        Assert.DoesNotContain("hid.dll", overrideCheck.Detail);

        var fix = client.RepairSteamStartupAndUiDll(forceCoreRedownload: false, relaunchSteam: false);
        Assert.True(fix.Succeeded);
        Assert.False(File.Exists(Path.Combine(steamDir, "dwmapi.dll")));
        Assert.True(File.Exists(Path.Combine(steamDir, "dwmapi.dll.disabled")));
        Assert.False(File.Exists(Path.Combine(steamDir, "xinput1_4.dll")));
        Assert.True(File.Exists(Path.Combine(steamDir, "xinput1_4.dll.disabled")));
        Assert.True(File.Exists(Path.Combine(steamDir, "version.dll")));
        Assert.True(File.Exists(Path.Combine(steamDir, "hid.dll")));

        var after = client.DiagnoseClient(steamDir).First(c => c.Name == "System DLL Overrides");
        Assert.True(after.Healthy);

        var restoreRes = client.RestoreDisabledSystemDllOverrides();
        Assert.True(restoreRes.Succeeded);
        Assert.True(File.Exists(Path.Combine(steamDir, "dwmapi.dll")));
        Assert.True(File.Exists(Path.Combine(steamDir, "xinput1_4.dll")));
        Assert.False(File.Exists(Path.Combine(steamDir, "dwmapi.dll.disabled")));

        var disableRes = client.DisableSystemDllOverrides(stopSteamFirst: false);
        Assert.True(disableRes.Succeeded);
        Assert.False(File.Exists(Path.Combine(steamDir, "dwmapi.dll")));
        Assert.True(File.Exists(Path.Combine(steamDir, "dwmapi.dll.disabled")));
        Assert.True(File.Exists(Path.Combine(steamDir, "hid.dll")));
    }

    [Fact]
    public async Task ArtifactService_FormatsSourceLabelsPrunesDeadMirrorsAndReports404Clearly()
    {
        Assert.Equal("steamtoolsapp/ManifestHub",
            ArtifactService.FormatSourceLabel("https://raw.githubusercontent.com/steamtoolsapp/ManifestHub/730/730.lua"));
        Assert.Equal("skyflarefox/Skyapi",
            ArtifactService.FormatSourceLabel("https://raw.githubusercontent.com/skyflarefox/Skyapi/refs/heads/main/730.zip"));
        Assert.Equal("steamtoolsapp/ManifestHub",
            ArtifactService.FormatSourceLabel("https://api.github.com/repos/steamtoolsapp/ManifestHub/git/trees/730"));
        Assert.Equal("steamtools.site",
            ArtifactService.FormatSourceLabel("https://steamtools.site/download"));

        var mirrors = new List<string>
        {
            "https://raw.githubusercontent.com/skyflarefox/Skyapi/refs/heads/main/{appId}.zip",
            "https://raw.githubusercontent.com/sushi-dev55-alt/sushitools-games-repo-alt/refs/heads/main/{appId}.zip",
            "https://raw.githubusercontent.com/SteamAutoCracks/ManifestHub/{appId}/{appId}.lua",
            "https://custom.example.invalid/{appId}.zip"
        };
        var removed = ConfigService.PruneDeadDefaultMirrors(mirrors);
        Assert.Equal(2, removed);
        Assert.Equal(2, mirrors.Count);
        Assert.Contains(mirrors, m => m.Contains("skyflarefox/Skyapi"));
        Assert.Contains(mirrors, m => m.Contains("custom.example.invalid"));

        var cfg = new AppConfig { SteamPath = _tempDir, MaxRetries = 0 };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs_art_404"));
        var cache = new CacheService(Path.Combine(_tempDir, "cache_art_404"));
        var dlDir = Path.Combine(_tempDir, "dl_art_404");
        using var http = new ResilientHttpClient(cfg, logger, new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var artifacts = new ArtifactService(cfg, cache, http, logger, dlDir);

        var (bundle, err) = await artifacts.DownloadBundleAsync(5072600);
        Assert.Null(bundle);
        Assert.NotNull(err);
        Assert.Contains("No Lua or manifest files found for AppID 5072600", err);
        Assert.Contains("steamtoolsapp/ManifestHub", err);
        Assert.Contains("skyflarefox/Skyapi", err);
        Assert.Contains("steamtools.site", err);
        Assert.DoesNotContain("raw.githubusercontent.com", err);

        // Unreleased game gets explicit release-date explanation in SteamInstallerService.
        var backups = new BackupService(Path.Combine(_tempDir, "bak_art_404"), logger);
        var installer = new SteamInstallerService(cfg, artifacts, backups, logger, Path.Combine(_tempDir, "cache_art_404"), dlDir);
        var futureGame = new GameResult
        {
            AppId = 5072600,
            Title = "Future Test Game",
            ReleaseDateText = "20 Jan, 2027",
            ReleaseDateUtc = DateTimeOffset.UtcNow.AddDays(30)
        };
        var result = await installer.InstallAsync(futureGame, new Progress<InstallStepProgress>());
        Assert.False(result.Succeeded);
        Assert.Contains("has not released yet", result.ErrorMessage);
        Assert.Contains("20 Jan, 2027", result.ErrorMessage);
    }

    [Fact]
    public async Task ResilientHttpClient_DownloadToFileResumesPartialHandles416AndCancelsCleanly()
    {
        var cfg = new AppConfig { MaxRetries = 1, RetryBaseDelayMs = 50 };
        var logger = new AppLogger(Path.Combine(_tempDir, "logs_dl_resume"));
        var fullPayload = Enumerable.Range(0, 1024).Select(i => (byte)(i % 251)).ToArray();

        // 1. Existing .part file -> sends Range header, appends 206 Partial Content body.
        var resumeTarget = Path.Combine(_tempDir, "resume.bin");
        await File.WriteAllBytesAsync(resumeTarget + ".part", fullPayload[..400]);
        long? requestedFrom = null;
        var resumeHandler = new StubHandler(req =>
        {
            requestedFrom = req.Headers.Range?.Ranges.FirstOrDefault()?.From;
            var resp = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(fullPayload[400..])
            };
            resp.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(400, 1023, 1024);
            resp.Content.Headers.ContentLength = 624;
            return resp;
        });

        using (var http = new ResilientHttpClient(cfg, logger, resumeHandler))
        {
            var reported = new List<(long Down, long? Total)>();
            var prog = new Progress<(long Down, long? Total)>(p => reported.Add(p));
            var res = await http.DownloadToFileAsync("https://example.invalid/resume.bin", resumeTarget, prog);
            Assert.True(res.Succeeded, res.ErrorMessage);
            Assert.Equal(206, res.StatusCode);
            Assert.Equal(400, requestedFrom);
            Assert.Equal(1024, res.BytesWritten);
            Assert.Equal(fullPayload, await File.ReadAllBytesAsync(resumeTarget));
            Assert.False(File.Exists(resumeTarget + ".part"));
        }

        // 2. Server returns 416 Range Not Satisfiable when .part is already complete -> finalizes cleanly.
        var completeTarget = Path.Combine(_tempDir, "complete.bin");
        await File.WriteAllBytesAsync(completeTarget + ".part", fullPayload);
        var handler416 = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));
        using (var http = new ResilientHttpClient(cfg, logger, handler416))
        {
            var res = await http.DownloadToFileAsync("https://example.invalid/complete.bin", completeTarget);
            Assert.True(res.Succeeded, res.ErrorMessage);
            Assert.Equal(200, res.StatusCode);
            Assert.Equal(1024, res.BytesWritten);
            Assert.Equal(fullPayload, await File.ReadAllBytesAsync(completeTarget));
            Assert.False(File.Exists(completeTarget + ".part"));
        }

        // 3. Cancellation returns cancelled message cleanly.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelTarget = Path.Combine(_tempDir, "cancel.bin");
        using (var http = new ResilientHttpClient(cfg, logger, handler416))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                http.DownloadToFileAsync("https://example.invalid/cancel.bin", cancelTarget, ct: cts.Token));
        }

        // 4. Mid-request cancellation returns cancelled tuple instead of retrying.
        var midCts = new CancellationTokenSource();
        var midHandler = new CancelAwareStubHandler((_, token) =>
        {
            midCts.Cancel();
            throw new OperationCanceledException(token);
        });
        using (var http = new ResilientHttpClient(cfg, logger, midHandler))
        {
            var res = await http.DownloadToFileAsync("https://example.invalid/mid.bin", cancelTarget, ct: midCts.Token);
            Assert.False(res.Succeeded);
            Assert.Contains("cancelled", res.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class CancelAwareStubHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request, cancellationToken));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
