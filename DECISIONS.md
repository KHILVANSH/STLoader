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

## 6. Performance, Memory Footprint & Diagnostics (P1)
- **WPF Software Render Mode (`RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly`)**: On Intel Arc / Iris GPUs, WPF's D3D9 pipeline (`igc1464.dll`, `igd9trinity64.dll`) consumed ~330+ MB of private/working-set driver overhead at idle (`494.6 MB WS / 417.3 MB Private`). Switching the WPF shell to `SoftwareOnly` while keeping `WebView2` video on-demand reduced idle RAM to **~150.7 MB WS / ~73.9 MB Private** (-69.5% WS / -82.3% Private).
- **Bitmap Decode Bounds & Wave Frame Rate**: `PosterService.DecodeBitmap` caps `DecodePixelWidth` (`180px` cards, `280px` categories), off-screen posters offload when scrolled or leaving Categories, and ambient wave `Storyboard` runs at `12fps` cleanly.
- **Navigation History**: `MainViewModel` maintains bounded Back/Forward stacks (`_navBackStack` / `_navForwardStack`) ignoring text-input sources and staying inert at boundaries.
- **Feedback Resilience**: `FeedbackService` caps payloads (`120` title / `4000` body / `3000` diagnostics), retries transient failures with exponential backoff + jitter, exposes exact server error details, and queues offline failures to `feedback-queue.json`.

## 7. Prerequisites, Updates, Toast, Cloud Sync & Credits
- **First-Load Prerequisites**: Checks `.NET 8.0 Desktop Runtime (x64)`, `Steam Client`, `SteamTools`, and `Edge WebView2 Runtime`, prompting with official download links or close option if any are missing.
- **Auto-Update & Top-Right Toast**: `AutoUpdateFromRepo` defaults to `false`; `ShowUpdateToastNotifications` defaults to `true` with a `"Turn Off Toast"` button directly on the top-right toast and a toggle in **Settings -> Updates & Notifications**.
- **Loaded Per-Game Cloud Toggles & Credits**: `Loaded` cards store per-AppID `SyncSaves`/`SyncAchievements`/`SyncFiles` rules, and **Settings** includes guided Cloud Sync setup instructions plus a **Credits** section.
- **Steam & SteamTools Diagnostics & Repair**: `SteamRepairService` diagnoses and fixes common issues (misplaced `.lua` files in `depotcache`, missing `addappid()`, corrupt `.lua`/`.manifest` headers, missing manifest references, absent depot content folders, malformed VDF configs, stale Steam caches, `steam.cfg` conflicts, Steam restart, `steam://flushconfig`, Defender exclusion, SteamTools loader repair, and Error 54 SteamStub DRM unpacking via Steamless), with both **Dry-Run Preview** and **Safe-Fix Only** modes.

## 8. Documents Workspace, Settings Architecture & Built-In Staging Engine (P2–P7)
- **Documents Root (`%USERPROFILE%\Documents\STLoader\`)**: Consolidates `cloud-saves\`, `achievements\`, `lua-scripts\`, `backups\`, `logs\`, `themes\`, `crashlogs\`, and `cache\` with idempotent migration and default cloud/achievement targets.
- **Two-Pane Settings**: Hides top search bar, sort selector, global navigation tabs, and cloud strip inside Settings (`ShowGlobalChrome`), organizing 8 sub-areas persisted in `LastSettingsSection`.
- **Built-In Primary Staging vs External SteamTools Fallback (P6)**: Chose managed C# `.lua` parsing + clean file/manifest staging (`BuiltInPrimary`) instead of authoring native proxy DLL hooks (`hid.dll`), keeping external `stplug-in` support behind an explicit `UseSteamToolsFallback` toggle in Settings.
- **Accessible Credits**: Added shell-API external link buttons with `AutomationProperties.Name`/`HelpText` and tab focus support in Settings -> About.

## 9. Silent In-App Updates & File-Only Patching (v1.5.1)
- **TwoWay Settings Tabs**: Kept `IsSettings*` properties writable (delegating `set => if (value) SelectedSettingsSection = ...`) so WPF RadioButton `IsChecked` `TwoWay` bindings never throw during `OnLayoutUpdated`.
- **Dual Distribution (File-Only Patch vs Standalone EXE)**: Because .NET single-file executables bundle managed IL (`STLoader.dll`) inside the `.exe`, a true file-only binary/code patch requires the unpacked distribution (`STLoader-files.zip`). `UpdateService` automatically checks whether `STLoader.dll` is present next to the host: when unpacked, `Update App Now` downloads compact `STLoader-patch.zip` files alone and swaps them silently; when standalone single-file `STLoader.exe`, it downloads `STLoader.exe` silently in the background, checks `MZ` PE headers, replaces the binary after process exit, and relaunches without prompts or browser popups. Additionally, `Sync Config Files` hot-updates `SourceUrls` from repository `config.default.json` without restarting.

## 10. Expanded P4 Animated Background Engine
- **Single-Host Composition (`AnimatedBackgroundHost` + `BackgroundSceneBuilder`)**: Replaced multiple inline hidden `<Viewbox>` canvases in `MainWindow.xaml` with a single `AnimatedBackgroundHost` that instantiates only the active theme's visual tree, animating exclusively `RenderTransform` (`Translate`/`Scale`/`Rotate`/`Skew`) and `Opacity` at `12fps` with zero layout thrash and zero per-frame `BlurEffect` pixel shaders.
- **Pause on Focus Loss / Hide / Reduced Motion**: `MainWindow` wires `Activated`, `Deactivated`, `StateChanged`, and `IsVisibleChanged` to `MainViewModel.IsWindowBlurredOrHidden`, pausing both the main canvas and all Appearance preview tiles whenever unfocused/minimized/hidden or when `SystemParameters.ClientAreaAnimation` is false (holding a composed mid-cycle static frame instead of blanking).
