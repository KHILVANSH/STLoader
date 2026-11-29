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

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
