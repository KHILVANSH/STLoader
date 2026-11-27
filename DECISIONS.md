# Design & Engineering Decisions

This document records every assumption and pragmatic technical choice made while building **STLoader**.

## 1. Stack Selection, Icon, Scrollbars & Theme Engine
- Chose **C# .NET 8 + WPF (`net8.0-windows`)** for native Windows Registry integration, self-contained single-file portability, and low-overhead desktop rendering.
- **Utilitarian Icon**: Multi-resolution (`16`, `32`, `48`, `256`) geometric `.ico` (`src/STLoader/Assets/app.ico`).
- **Theme & Wavy Background**: Defaults to `SystemDefault` (`AppsUseLightTheme` Windows registry key), with manual `Dark` (`#0D0D0D` base, `#FFFFFF` text, `#00FF85` / `#1E90FF` / `#FF0099` accents) and `Light` (`#F4F7FB` base, icy-blue translucent Bezier wave ribbons).
- **Custom Scrollbars & Dropdowns**: `App.xaml` overrides `ScrollBar` `ControlTemplate` for sleek rounded vertical/horizontal bars without default Aero grey buttons, and `ThemedCombo` replaces the default Windows white `ComboBox` popup.

## 2. Lag-Free Debounced Search, Loader & Categories
- **Typing Performance**: Removed synchronous per-keystroke catalog disk deserialization and UI grid rebuilds. `CacheService` keeps `catalog.json` cached in memory, while `MainViewModel` cancels stale enrichments, displays `"Looking for matching games..."`, waits `SearchDebounceMs` (`1100ms` default, or immediate on `Enter`), and executes search/ranking off the UI thread.
- **Search By Category**: `SearchService.GetCuratedCategories()` + `SearchByCategoryAsync()` queries `store.steampowered.com/search/results/?tags={tagId}&category1=998&json=1`, parsing AppIDs and titles directly while displaying tinted header preview cards with category explanations.

## 3. NSFW Content Filtering
- **Off by Default**: `AppConfig.ShowNsfwContent` defaults to `false`. `SearchService.CheckNsfwMetadataAsync` checks all search/category candidates via `MetadataService` (`appdetails` `content_descriptors.ids` `3`/`4`, `content_descriptors.notes`, and ESRB `AO` ratings) **before** rendering `Results` — catching titles like `HuniePop` and `A Secret Stay With : Veronica` even when Steam sets `required_age: 0` and titles lack explicit keywords.
- When NSFW results are filtered out (or an explicit NSFW query yields 0 visible results), `NsfwPromptDialog` asks whether to enable `ShowNsfwContent`; choosing "Keep Hidden" keeps all NSFW items excluded from the grid.

## 4. Media Carousel, Large Lightbox, Slider Sync & Mouse Navigation
- **Single Prev/Next Pair + Counter + Expand**: Kept one large `< Previous` / `Next >` button pair with an active index counter (`e.g. 2 / 8`) below the thumbnail strip plus an `Expand Larger` lightbox modal (`1040x680` max) for both screenshots and `WebView2` + `hls.min.js` trailer playback.
- **Smooth Slider Tracking & Mouse Navigation**: Clicking `< Previous` / `Next >` smoothly animates `MediaStripScroll` to center the selected thumbnail; mouse `XButton1`/`XButton2` steps Prev/Next, and `PreviewMouseWheel` / `WM_MOUSEHWHEEL` (`0x020E`) drives a 60fps damped `CompositionTarget.Rendering` scroll ease instead of abrupt jumps.

## 5. Feedback System Architecture (Option 2 Serverless Proxy)
- Added `FeedbackDialog` + `FeedbackService` posting sanitized feedback/diagnostics to `FeedbackEndpointUrl`, paired with a ready-to-deploy Cloudflare Worker template in `docs/feedback-worker/worker.js`. The Fine-Grained GitHub PAT (`issues:write`) is kept exclusively in Cloudflare Worker secrets (`wrangler secret put GITHUB_TOKEN`) and never embedded in the public repository or compiled executable.

## 5. Prerequisites, Updates, Toast, Cloud Sync & Credits
- **First-Load Prerequisites**: Checks `.NET 8.0 Desktop Runtime (x64)`, `Steam Client`, `SteamTools`, and `Edge WebView2 Runtime`, prompting with official download links or close option if any are missing.
- **Auto-Update & Top-Right Toast**: `AutoUpdateFromRepo` defaults to `false`; `ShowUpdateToastNotifications` defaults to `true` with a `"Turn Off Toast"` button directly on the top-right toast and a toggle in **Settings -> Updates & Notifications**.
- **Loaded Per-Game Cloud Toggles & Credits**: `Loaded` cards store per-AppID `SyncSaves`/`SyncAchievements`/`SyncFiles` rules, and **Settings** includes guided Cloud Sync setup instructions plus a **Credits** section.
- **Steam & SteamTools Diagnostics & Repair**: `SteamRepairService` diagnoses and fixes common issues (misplaced `.lua` files in `depotcache`, missing `addappid()`, corrupt `.lua`/`.manifest` headers, missing manifest references, stale Steam `appcache`/`httpcache`, `steam.cfg` conflicts, Steam restart, `steam://flushconfig`, Defender exclusion, SteamTools loader repair, and Error 54 SteamStub DRM unpacking via Steamless), backing up any modified or removed files to `backups/YYYYMMDD-HHMMSS/` first.
