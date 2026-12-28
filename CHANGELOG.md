# Changelog

## v1.5.6 (2026-12-28)
- **Dead Mirror Cleanup & Clear 404 Errors**: Removed dead/broken default artifact mirrors (`sushi-dev55-alt/sushitools-games-repo-alt` and `SteamAutoCracks/ManifestHub/{appId}/{appId}.lua`), auto-pruned them from existing `config.json` files (keeping custom user mirrors), aligned `config.default.json` default timeouts (`12s` / `20s`), formatted GitHub sources as `owner/repo` instead of repeating `raw.githubusercontent.com`, and replaced repeated `HTTP 404` spam with clear plain-English messages (including explicit unreleased / coming-soon game detection).
- **Processing Log Wrap Fix**: Disabled horizontal scrolling inside `ProcessingLogsScroll` so long log lines wrap cleanly and the bright white scrollbar corner square is eliminated.

## v1.5.5 (2026-12-28)
- **Non-Valve System DLL Override Fixer**: Added `CheckSystemDllOverrides`, `DisableSystemDllOverrides`, `RestoreDisabledSystemDllOverrides`, and `OpenWindowsSecurityThreats` to `SteamClientRepairService` to catch and fix third-party DLL overrides (`dwmapi.dll`, `xinput1_4.dll`, `version.dll`, `winmm.dll`, `wsock32.dll`, `dinput8.dll`) that cause `Failed to load steamui.dll` even when running Steam as Administrator. Compares against `package\steam_client_win64.installed`, flags unreadable/AV-blocked files, renames conflicts in place to `.disabled` (reversible), and leaves `hid.dll` untouched.
- **Simpler Steam Repair UI**: Reorganized **Settings -> Repair** for non-technical users with a top **Start Here — Quick Fix** card (`Check Steam`, `Auto-Fix Common Issues`), inline result & log bar, plain-English problem groups (**Steam Won't Open / steamui.dll Error**, **Still Blocked by Windows Security or Network?**, **Stuck Downloads, Blank Store & Game Crashes**, **Advanced & Library Tools**), plain-English tooltips, smart diagnostic guidance, a **Protection History** shortcut, and an explicit confirmation prompt before adding a Windows Defender folder exclusion.

## v1.5.4 (2026-12-21)
- **Reliable Happy-Eyeballs Resumable Updater**: Fixed `Download timed out` errors on networks with broken IPv6 or blackholed GitHub CDN nodes (e.g., `185.199.109.133`) by adding IPv4-preferred staggered parallel TCP racing (`ConnectHappyEyeballsAsync`, RFC 8305 style) inside `ResilientHttpClient`, giving large downloads a dedicated streaming handler (`25s` connect timeout, `45s` per-chunk stall timeout, `HTTP Range` `206`/`416` resume), showing live `MB/s` download speed, raising default timeouts (`12s` connect / `20s` request), adding a **Cancel** button during downloads, and enforcing `-ErrorAction Stop` retry semantics in the background swapper.
- **Opaque Update Toast Layout**: Switched the top-right update toast to solid `ComboDropdownBg` with `Panel.ZIndex="100"` so buttons underneath no longer bleed through behind status text.
- **Expanded Steam Diagnostics & Repair Suite**: Added `SteamClientRepairService` and categorized **Settings -> Repair** panels covering `steamui.dll` PE/arch checks, `Force Core Repair`, compatibility flag cleanup, `.crash`/`package` staging cleanup, `SteamService.exe /repair`, `steam://` protocol repair, VDF/manifest validation and `.bak` restore, download/web/shader cache clears, dead library folders, drive space, VC++ runtime checks, DNS/CDN flush, firewall allow rules, force stop, and safe CEF launch flags.

## v1.5.3 (2026-12-04)
- **Display-Synced Fluid Animations**: Removed artificial frame caps so background themes, thumbnail scrolling, update toast countdowns, and install/download progress bars match the active monitor refresh rate smoothly (capped cleanly for battery/CPU efficiency) without choppy stepping.
- **Cleaner UI Copy**: Simplified Settings, Appearance, and update toast copy to remove technical jargon and status clutter.

## v1.5.2 (2026-12-04)
- **14 Token-Driven Background Themes (`AnimatedBackgroundHost` + `BackgroundSceneBuilder`)**: Expanded Appearance backgrounds to include all 12 new themes (`Drifting Gradient Mesh`, `Dim Parallax Starfield`, `Scanline Sweep`, `Rain on Glass`, `Bokeh Dust Motes`, `Isometric Grid Pulse`, `Aurora Bands`, `Topographic Contours`, `Film Grain + Vignette`, `Hex Lattice Travel`, `Ink Bloom`, `Vinyl Groove Rotation`) alongside default `Layered Waves` and zero-motion `Calm Static`, with live muted preview tiles inside **Settings -> Appearance**, automatic pause on blur/minimize/hide, and static mid-frame hold under Windows Reduced Motion.
- **Clean Shutdown & WebView2 Disposal**: Fixed lingering background processes after exit via `MainWindow.ForceCleanupBeforeExit()`, `App.OnExit` shutdown guards, idempotent `MainViewModel.Dispose()`, and synchronous `WebView2` teardown.
- **Streaming Updater & Timed Auto-Dismiss Toast**: Switched `UpdateService.ApplySilentUpdateAsync` to streaming disk downloads via `ResilientHttpClient.DownloadToFileAsync` (10-minute transfer timeout, zero 163 MB LOH allocations, live `%` & MB progress bars, write-access preflight check); upgraded the top-right update toast with a shrinking timed go-away countdown bar that pauses on mouse hover or during active downloads and closes automatically at zero.

## v1.5.1 (2026-12-04)
- **Startup XAML Crash Fix**: Added property setters on `MainViewModel.IsSettingsGeneral` through `IsSettingsAbout` (and explicit assembly-qualified `MainWindow` icon pack URI) so WPF `TwoWay` RadioButton bindings attach cleanly during `MainWindow.Show()` without throwing `InvalidOperationException`.
- **Silent In-App Self-Update & File-Only Patching**: Replaced browser redirects on `Update App Now` (both in **Settings -> Network** and the top-right update toast) with silent in-app updates:
  - **File-Only Patch Mode** (`STLoader-patch.zip`): When running from the unpacked multi-file bundle (`STLoader-files.zip`), STLoader downloads only the compact changed files (`STLoader.dll`, deps/runtimeconfig, `config.default.json`), swaps them silently in the background, and restarts cleanly without downloading a monolithic `.exe`.
  - **Live Config File Sync** (`Sync Config Files`): Pulls updated `config.default.json` source definitions directly into the active config without needing an `.exe` download or app restart.
  - **Standalone EXE Silent Swap**: When running portable single-file `STLoader.exe`, validates the PE header in memory, swaps silently via hidden background PowerShell with retry backoff, and restarts cleanly without installation wizards or browser popups.

## v1.5.0 (2026-12-04)
- **Built-in Staging Engine & SteamTools Toggle (P6)**: Added [INJECTOR_DESIGN.md](INJECTOR_DESIGN.md) and `LuaScriptParser`; `BuiltInPrimary` stages scripts into `%USERPROFILE%\Documents\STLoader\lua-scripts\` and depot manifests cleanly with backup-safe unload, while keeping external SteamTools (`stplug-in`) behind a toggle in **Settings -> Injection**.
- **Accessible Credits Redirects (P7)**: Added keyboard-focusable, screen-reader-labelled external links (`Open GitHub Repository`, `Releases Page`, `Report Bug / Issues`) inside **Settings -> About & Feedback**.
- **Enhanced Steam Repair Suite (P5)**: Added `DiagnosticSeverity` levels (`[OK]`, `[WARN]`, `[CRIT]`), **Dry-Run Preview**, **Safe-Fix Issues**, absent depot content checks (`appmanifest_*.acf`), corrupt VDF syntax detection, orphaned manifest checks, and `steam.cfg` `BootStrapperInhibitAll` cleanup.
- **Settings Overhaul & Animated Backgrounds (P3 & P4)**: Replaced monolithic Settings page with 8 deep-linked sub-areas (`General`, `Appearance`, `Paths`, `Injection`, `Repair`, `Network`, `Advanced`, `About`), hiding search bar and top toolbar chrome while in Settings; added 4 subtle `12fps` token-driven background styles (`Waves`, `Aurora`, `Mesh`, `Static`) with live previews and Windows reduced-motion support.
- **Documents Workspace (`%USERPROFILE%\Documents\STLoader\`) (P2)**: Automatic creation of `cloud-saves\`, `achievements\`, `lua-scripts\`, `backups\`, `logs\`, `themes\`, `crashlogs\`, and `cache\`, idempotent migration from legacy folders, and default cloud/achievement targets.
- **Bug Cluster Fixes (P1)**:
  - Cut idle RAM by ~70% Working Set (`494.6 MB -> 150.7 MB`) and ~81% Private (`417.3 MB -> 79.6 MB`) via WPF `RenderMode.SoftwareOnly`, bounded poster decoding (`DecodePixelWidth`), and `12fps` background cadence.
  - Fixed Mouse `XButton1`/`XButton2` Back/Forward history stacks with text-input guards.
  - Hardened `FeedbackService` with payload caps, 3x exponential backoff + jitter, full HTTP error text surfacing, and offline queueing (`Retry Queued`).

## v1.4.2 (2026-11-29)
- Fixed `ItemsControl is inconsistent with its items source` crash storm during game load/unload by replacing virtualized `ProcessingLogs` `ListBox` + synchronous `ScrollIntoView` with deferred scrolling on `ItemsControl`.
- Added sanitized `crashlogs\` reporting and `CrashReportDialog` with one-click crash log, Explorer folder, clipboard, and bug-report redirect actions.

## v1.4.1 (2026-11-27)
- Filtered 18+ / NSFW categories strictly against verified adult metadata descriptors (`content_descriptors` `3`/`4`, adult notes) and added Steam mature cookies.

## v1.4.0 (2026-11-27)
- Added dark/light DWM window title bars, themed feedback dropdowns, Steamworks redist (`228980–228999`) repair improvements, guided 3-step cloud backup UX, 25 categories with **Load More** pagination, viewport skeleton card offloading, and cryptographic random catalog sampling.
