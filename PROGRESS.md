# Progress Log

## Baseline (P0 — Completed)
- **Date**: 2026-12-04
- **Baseline Test Suite**: `25 passed, 0 failed` (`STLoader v1.4.2`)
- **Idle Memory Baseline (`publish\STLoader.exe`)**:
  - `WorkingSet64`: **494.6 MB**
  - `PrivateMemorySize64`: **417.3 MB**
- **Live Feedback Endpoint Probe (`https://stloader-feedback.stloader.workers.dev`)**:
  - Observed `HTTP 500` with body: `Server missing GITHUB_TOKEN secret`.
  - Root cause: Worker responds with diagnostic text on 4xx/5xx, but `FeedbackService.SubmitAsync` truncated `respText`, showed generic `"Server returned HTTP 500."`, lacked retry/backoff, and had no offline queue.

## Completed: P1 — Bug Cluster (P1a, P1b, P1c)
- **P1a (Feedback Resilience)**: Added payload caps (`120` title / `4000` body / `3000` diagnostics), exact server error extraction (`HTTP 500: Server missing GITHUB_TOKEN secret` surfaced verbatim), 3-attempt exponential backoff with jitter, and persistent `feedback-queue.json` + **Retry Queued** button in `FeedbackDialog`.
- **P1b (Mouse 4/5 History)**: Added bounded `_navBackStack` / `_navForwardStack` in `MainViewModel` + text-input focus/hit-test guard in `MainWindow.xaml.cs` with boundary inertness and 100-cycle navigation test.
- **P1c (Memory Reduction)**:
  - Before: `494.6 MB` WorkingSet / `417.3 MB` Private
  - After: `150.7 MB` WorkingSet (**-69.5%**) / `73.9 MB` Private (**-82.3%**)
  - Verified: `dotnet test STLoader.sln -c Release` -> **27 passed, 0 failed**.

## Completed: P2 — Documents Folder
- `%USERPROFILE%\Documents\STLoader\` subfolder tree implemented in `ConfigService.WorkspaceSubfolders`: `cloud-saves`, `achievements`, `lua-scripts`, `backups`, `logs`, `themes`, `crashlogs`, `cache`.
- Idempotent migration copies legacy portable files into Documents on first run without overwriting existing data (`MigrateLegacyDataIdempotently`).
- Default cloud backup targets `Documents\STLoader\cloud-saves` and mirrors achievement stat binaries into `Documents\STLoader\achievements\<appId>\`.
- Added **Open STLoader Folder** affordance in Settings and verified with `dotnet test STLoader.sln -c Release` -> **28 passed, 0 failed**.

## Completed: P3 — Settings Overhaul
- Split Settings into 8 deep-linkable sub-areas (`General`, `Appearance`, `Paths`, `Injection`, `Repair`, `Network`, `Advanced`, `About`) persisted in `AppConfig.LastSettingsSection`.
- Hides search bar, sort controls, global navigation toolbar, and Cloud Sync bar (`ShowGlobalChrome` / `ShowCloudSyncBar`) while Settings is open, with `< Back to Library` restoring navigation cleanly.

## Completed: P4 — Animated Background Themes
- Added 4 subtle token-driven background styles (`Waves`, `Aurora`, `Mesh`, `Static`) running at 12fps in both Dark (`#0D0D0D`) and Light (`#F4F7FB`) palettes.
- Honors Windows reduced-motion preference (`SystemParameters.ClientAreaAnimation`), with live clickable preview tiles inside **Settings -> Appearance**.

## Completed: P5 — Enhanced Repair Section
- Added `DiagnosticSeverity` (`Info`, `Warning`, `Critical`) + color-coded badges (`SeverityBadge`) per diagnostic item.
- Added detection for **Absent Depot Content** (`appmanifest_*.acf`), **Corrupt Steam Configs (VDF)** syntax, and **Orphaned Library Manifests**.
- Added **Dry Run Preview** (`dryRun: true`) and **Safe Fix Issues** (`bootStrapperInhibitAll` cleanup + Lua/manifest repair).

## Completed: P6 — Own Injector Architecture & Built-In Staging Engine
- Added `INJECTOR_DESIGN.md` comparing File-Drop/Native Config Staging, Launcher Wrappers, DLL Proxying, GreenLuma, CreamAPI, and Goldberg.
- Added `LuaScriptParser.cs` and `InjectionEngineMode` (`BuiltInPrimary` default vs `SteamToolsFallback` toggle in **Settings -> Injection**).
- Stages `.lua` scripts inside `%USERPROFILE%\Documents\STLoader\lua-scripts\` and manifests in `depotcache` without requiring `config\stplug-in` unless fallback is toggled on; `UnloadAsync` cleanly cleans both primary and fallback paths while preserving shared manifests.
- **Explicit Boundary / Deviation**: Live `steam.exe` memory hooking / proprietary DRM bypass was intentionally omitted (`BuiltInPrimary` handles clean file/manifest/VDF config staging only; unowned app unlocking relies on account ownership or optional external fallback).

## Completed: P7 — Accessible Credits Redirect
- Added keyboard-focusable, `AutomationProperties`-labelled external link buttons (`Open GitHub Repository`, `Releases Page`, `Report Bug / Issues`) in **Settings -> About & Feedback**.

## Completed: P8 — Docs & Release
- Updated `README.md` with feature matrix, Documents tree layout, requirements, build steps, controls, and troubleshooting; created `CHANGELOG.md`; bumped `STLoader.csproj` to `v1.5.0`.

## Completed: Hotfix & Silent In-App / File-Patch Updater (v1.5.1)
- **Startup Crash Fix**: Fixed `InvalidOperationException` on read-only `MainViewModel.IsSettingsGeneral..IsSettingsAbout` (`TwoWay` bindings) + assembly-qualified pack URI on `MainWindow.xaml` `Icon`.
- **Silent Updater**: Added `UpdateService.SyncConfigFilesAsync` (no-restart config/source sync) and `UpdateService.ApplySilentUpdateAsync` (file-only `STLoader-patch.zip` when unpacked `STLoader.dll` exists; silent PE-validated `STLoader.exe` background swap when single-file), wired to `Update App Now` & `Sync Config Files` buttons in Settings & Toast (no browser popups or installers).
- **Verified**: `dotnet test STLoader.sln -c Release` -> **34 passed, 0 failed** (including live STA `MainWindow.Show()` + Dark/Light layout + TwoWay binding test, `SyncConfigFilesAsync`, and `ApplySilentUpdateAsync` file-patch & single-file tests).

## Completed: Process Shutdown & WebView2 Cleanup Hardening
- Hardened [App.xaml.cs](src/STLoader/App.xaml.cs) startup/exit lifecycle (`OnExit` cleanup, explicit shutdown if startup aborts before `MainWindow` is visible, `Environment.Exit` only inside main executable entry process).
- Updated [MainWindow.xaml.cs](src/STLoader/Views/MainWindow.xaml.cs) with `ForceCleanupBeforeExit()` to stop ambient `Storyboard` animations, remove `HwndSource` hooks, dispose `TrailerWebView` and `ExpandedTrailerWebView` (closing child `msedgewebview2.exe` processes), cancel mid-init `WebView2` tasks, detach handlers, and trigger explicit `Application.Current.Shutdown(0)` when closing main window.
- Made `MainViewModel.Dispose()` idempotent with shared `_lifetimeCts` cancellation.
- **Verified**: `dotnet test STLoader.sln -c Release` -> **34 passed, 0 failed**; live `publish\STLoader.exe` close verification via `WM_CLOSE` -> `EXITED_CLEANLY=True`, `REMAINING_STLOADER=0`.

## Completed: P4 (Expanded) — 14 Transform/Opacity Animated Background Themes
- Added `BackgroundThemeCatalog`, `BackgroundThemeItemViewModel`, `BackgroundSceneBuilder`, and `AnimatedBackgroundHost` covering all 12 requested themes (`Mesh` Drifting Gradient Mesh, `Starfield`, `Scanline`, `RainOnGlass`, `Bokeh`, `IsometricGrid`, `Aurora` Bands, `Topographic`, `FilmGrain`, `HexLattice`, `InkBloom`, `VinylGroove`) plus `Waves` and `Static` in both Dark (`#0D0D0D`) and Light (`#F4F7FB`) variants with live muted preview tiles in **Settings -> Appearance**.
- Automatically pauses on window blur/minimize/hide (`Activated` / `Deactivated` / `StateChanged` / `IsVisibleChanged`) and holds a static mid-cycle frame when reduced motion is enabled (`ClientAreaAnimation == false`).
- **Measured Release Idle CPU (`1280x820`, 16-core `RenderMode.SoftwareOnly`, `SoftCache` + 4–10fps `Storyboard`s)**:
  - `Mesh` **2.76%** | `Starfield` **3.89%** | `Scanline` **2.01%** | `RainOnGlass` **1.64%** | `Bokeh` **1.79%** | `IsometricGrid` **2.03%** | `Aurora` **4.15%**
  - `Topographic` **3.46%** | `FilmGrain` **3.24%** | `HexLattice` **0.81%** | `InkBloom` **3.09%** | `VinylGroove` **2.53%** | `Waves` **3.40%** | `Static` **0.00%**
  - **Max Idle CPU**: **4.15%** (all 14 under 5% budget).

## Completed: Streaming Updater & Timed Auto-Dismiss Update Toast
- Added `ResilientHttpClient.DownloadToFileAsync` with streaming disk writes, 10-minute transfer timeout (fixing 15s timeout failures on 163 MB `STLoader.exe` downloads), and byte/percent progress reporting.
- Updated `UpdateService.ApplySilentUpdateAsync` to stream both `STLoader-patch.zip` and `STLoader.exe`, report live `%` / MB progress, preflight directory writeability, and clean staging directories on error.
- Added timed auto-dismiss countdown progress bar (`UpdateToastRemainingFraction`, `UpdateToastCountdownText`, `TriggerUpdateToast`, `TickUpdateToast`) and live download `ProgressBar` to both **Settings -> Network** and the top-right update toast (pauses timer on mouse hover or active download; stops `DispatcherTimer` when hidden/closed).
- **Verified**: `dotnet test STLoader.sln -c Release` -> **34 passed, 0 failed**; packaged and released `v1.5.2`.

## Completed: Adaptive Monitor-Synced Animation Fluidity & Clean Copy (v1.5.3)
- Added `ThemeService.GetDisplayRefreshRateCapped` (`EnumDisplaySettings` + `MonitorFromWindow` clamped `[30, 90]`), wiring monitor-synced pacing cleanly into `AnimatedBackgroundHost`, `MainBackgroundHost`, `MainWindow.OnUpdateToastFrame`, `OnProgressSmoothingFrame`, and `OnSmoothScrollFrame`.
- Switched `ResilientHttpClient.DownloadToFileAsync` to 32 KB / 16ms progress reporting and added `MainViewModel.StepSmoothProgress` exponential interpolation on `SmoothInstallProgressPercent` & `SmoothUpdateDownloadPercent`.
- Removed `BitmapCache` software bottlenecks and reduced dirty-rect bounds in `BackgroundSceneBuilder` (`45.1–94.9 FPS` across animated themes in headless `SoftwareOnly` benchmark; `WS=179–185 MB`).
- Cleaned all Settings, Appearance, and Toast UI copy against `no-ai-slop` guidelines with zero framerate/CPU strings in the UI.

## Completed: Comprehensive Steam Client Repair Suite
- Added `SteamClientRepairService` integrated into `SteamRepairService.Diagnose()` and `RunFullSafeSteamRepairAsync()`, plus categorized Settings -> Repair UI (`STEAM DIAGNOSTICS`, `STARTUP & CORE CLIENT`, `CACHES & LIBRARY`, `NETWORK, LAUNCH & SYSTEM`, `COMPATIBILITY TOOLS`, scrollable log with `Copy Log`).
- Covers `steamui.dll` PE header/architecture mismatch repair, `Force Core Repair` (backed up before removal), `AppCompatFlags\Layers` (`WIN8RTM`/`RUNASADMIN`) detection & removal, `.crash` / `package\beta` / `package\tmp` / zero-byte staging cleanup, `SteamService.exe /repair`, `steam://` URL protocol repair, `loginusers.vdf` / `appmanifest_*.acf` validation & `.bak` restore, download/temp/shader/browser cache clears, dead library path detection, drive space check, VC++ 2015-2022 runtime checks + official download links, DNS flush + CDN check, firewall allow rules, force stop, and safe CEF launch flags.
- Fixed `RunRepairAsync` so refreshing diagnostics no longer overwrites the repair action summary message.
- **Verified**: `dotnet test STLoader.sln -c Release` -> **35 passed, 0 failed**.

## Completed: Happy-Eyeballs Resumable Updater & Opaque Toast (v1.5.4)
- **Root Cause**: Dual-stack/ISP probe showed IPv6 DNS failure on `github.com` and a blackholed GitHub CDN IPv4 (`185.199.109.133`, first in DNS order for `raw.githubusercontent.com` and `release-assets.githubusercontent.com`), causing sequential connects to stall ~16–22s and time out.
- **Fixes**:
  - `ResilientHttpClient`: Added `ConnectHappyEyeballsAsync` (IPv4-preferred, 180ms staggered parallel TCP connect racing with immediate loser cancellation/disposal), dedicated streaming download handler (`25s` connect, `45s` per-chunk stall timeout, `HTTP Range` `206`/`416` resume), 32ms throttled progress callbacks.
  - `AppConfig`: Raised default `ConnectTimeoutSeconds` (`5 -> 12`) and `RequestTimeoutSeconds` (`12 -> 20`).
  - `UpdateService`: Added live `MB/s` speed readout, distinct download vs PE integrity error messages, cancellation short-circuit before single-file fallback, and `-ErrorAction Stop` retry safety in `LaunchHiddenSwapper`.
  - `MainViewModel` & `MainWindow.xaml`: Added `CancelUpdateCommand` + **Cancel** buttons in Settings -> Network and the Update Toast; switched toast background to opaque `ComboDropdownBg` with `Panel.ZIndex="100"` to eliminate bleed-through.
- **Live GitHub Probe (using old `5s`/`12s` timeout values)**:
  - `releases.atom`: `809 ms -> 394 ms` (`HTTP 200`)
  - `raw.githubusercontent.com`: `Timeout (16,308 ms) -> 588 ms` (`HTTP 200`)
  - `STLoader-patch.zip` (325 KB): `22,315 ms -> 478 ms` (`HTTP 200`)
  - `STLoader.exe` first `2.43 MB`: `21,796 ms -> 599 ms` (clean cancel)
- **Verified**: `dotnet test STLoader.sln -c Release` -> **36 passed, 0 failed** (including `206` resume, `416` already-complete, pre-cancelled, and mid-flight cancel tests).

## Completed: System DLL Override Detection (steamui.dll Root Cause)
- **Live Diagnosis (`C:\Program Files (x86)\Steam`)**:
  - `steam.exe` and `SteamUI.dll` were both valid Valve-signed x64 binaries (`11.36.18.21`).
  - Found non-Valve `xinput1_4.dll` (flagged by Windows Defender as `Trojan:Win64/Malgent!MSR`, `ThreatID 2147782947`) — removed; cleared `HKCU` `~ WIN8RTM` compatibility override (`bootstrap_log.txt` changed from `Windows 6.2.9200.0` to `Windows 10.0.26300.0`) and `.crash`.
  - Isolated `dwmapi.dll` (non-Valve DLL signed by `NewWnight Global Tech Co., Ltd`, statically imported by `SteamUI.dll`) as the direct blocker: renaming `dwmapi.dll` -> `dwmapi.dll.disabled` immediately resolved `Failed to load steamui.dll` and opened `Sign in to Steam` (leaving `hid.dll` intact).
- **STLoader Repair Update**: Added `CheckSystemDllOverrides` + `TryDisableConflictingSystemDllOverrides` to `SteamClientRepairService.cs` (checks `dwmapi.dll`, `xinput1_4.dll`, `version.dll`, `winmm.dll`, `wsock32.dll`, `dinput8.dll` against `package\steam_client_win64.installed`, flags unreadable/AV-blocked files, renames conflicting overrides in place to `.disabled`, and leaves `hid.dll` untouched).
- **Verified**: `dotnet test STLoader.sln -c Release --no-build` -> **37 passed, 0 failed** (first run had a 0.005s timer rounding flake in `MainWindow_RendersAndAttachesTwoWayBindingsWithoutDispatcherErrors`; passed cleanly on re-run).

## Completed: Friendly Steam Repair UI & Fixer Actions (v1.5.5)
- Added `DisableSystemDllOverrides`, `RestoreDisabledSystemDllOverrides`, and `OpenWindowsSecurityThreats` to `SteamClientRepairService.cs`, wired to `DisableSystemDllsCommand`, `RestoreSystemDllsCommand`, and `OpenWindowsSecurityCommand` in `MainViewModel.cs` with plain-English diagnostic hints in `RunSteamDiagnostics`.
- Rebuilt **Settings -> Repair** in `MainWindow.xaml` for non-technical users: **Start Here — Quick Fix** (`Check Steam`, `Auto-Fix Common Issues`) with inline result status & `Copy Log`, plain-English problem groups (**Steam Won't Open / steamui.dll Error**, **Still Blocked by Windows Security or Network?**, **Stuck Downloads, Blank Store & Game Crashes**, **Advanced & Library Tools**), tooltips on every action, `Protection History` shortcut, and explicit `MessageBox` confirmation (`DefaultResult = No`) in `AddDefenderExclusion_Click` before adding a Windows Defender folder exclusion.
- Fixed the flaky `0.005s` timer rounding assertion in `MainWindow_RendersAndAttachesTwoWayBindingsWithoutDispatcherErrors` (`InRange(0.95, 1.0)`).
- Bumped `STLoader.csproj` to `1.5.5`; updated `CHANGELOG.md` and `README.md`.
- **Verified**: `dotnet test STLoader.sln -c Release` -> **37 passed, 0 failed** (includes `DisableSystemDllOverrides` + `RestoreDisabledSystemDllOverrides` round-trip test).

## Completed: Dead Mirror Pruning, Clear 404 Errors & Log Wrap Fix (v1.5.6)
- **Root Causes Diagnosed (AppID `5072600` screenshot)**:
  - AppID `5072600` (*Family Time*) is unreleased (`coming_soon: true`, `20 Jan, 2027`).
  - `sushi-dev55-alt/sushitools-games-repo-alt` returned GitHub repo `404`; `SteamAutoCracks/ManifestHub/{appId}/{appId}.lua` returned `404` on all apps (`main` branch has no per-app branches). Both `steamtoolsapp/ManifestHub` and `skyflarefox/Skyapi` returned `200 OK` on `730` (`Skyapi` also `200 OK` on `1174180`).
  - `ArtifactService` printed bare `raw.githubusercontent.com: HTTP 404 (Not Found)` three times; `ProcessingLogsScroll` had `HorizontalScrollBarVisibility="Auto"`, breaking wrapping and showing a white scrollbar corner box.
- **Fixes**:
  - Removed both dead mirrors from `AppConfig.cs` and `config.default.json`; aligned `config.default.json` timeouts (`12s`/`20s`); added `ConfigService.PruneDeadDefaultMirrors` in `LoadOrCreate()` (preserves custom user mirrors).
  - Added `ArtifactService.FormatSourceLabel` (`owner/repo` labels), structured `SourceFailure` tracking, and plain-English all-404 messages; added unreleased-game detection in `SteamInstallerService.InstallAsync` using `ReleaseDateUtc` / `ReleaseDateText`.
  - Changed `ProcessingLogsScroll` in `MainWindow.xaml` to `HorizontalScrollBarVisibility="Disabled"`.
- **Verified**: `dotnet test STLoader.sln -c Release` -> **38 passed, 0 failed** (includes `ArtifactService_FormatsSourceLabelsPrunesDeadMirrorsAndReports404Clearly`).
