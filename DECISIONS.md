# Design & Engineering Decisions

This document records every assumption and pragmatic technical choice made while building **STLoader**.

## 1. Stack Selection, Icon & Theme Engine
- Chose **C# .NET 8 + WPF (`net8.0-windows`)** for native Windows Registry integration, self-contained single-file portability, and low-overhead desktop rendering.
- **Utilitarian Icon**: Multi-resolution (`16`, `32`, `48`, `256`) geometric `.ico` (`src/STLoader/Assets/app.ico`).
- **Theme & Wavy Background**: Defaults to `SystemDefault` (`AppsUseLightTheme` Windows registry key), with manual `Dark` (`#0D0D0D` base, `#FFFFFF` text, `#00FF85` / `#1E90FF` / `#FF0099` accents) and `Light` (`#F4F7FB` base, icy-blue translucent Bezier wave ribbons). All dropdowns (`ComboBox` + `Popup`) use custom `ControlTemplate` resources so the Sort and Settings menus always match the active theme.

## 2. First-Load Prerequisites & Launch Reliability
- **Prerequisite Check**: On first launch (`PrerequisitesChecked == false`), `PrerequisiteService` checks system `.NET 8.0 Desktop Runtime (x64)`, `Steam Client`, `SteamTools (hid.dll / config\stplug-in)`, and `Edge WebView2 Runtime`. When any prerequisite is missing, `PrerequisiteDialog` prompts the user to open official download pages or close the app (or re-check / ignore).
- **Read-only Startup Safety**: `ConfigService`, `CacheService`, and `MainWindow` (for `WebView2` `UserDataFolder`) automatically fall back to `%LocalAppData%\STLoader` if `AppContext.BaseDirectory` is not writable, preventing silent launch failures when the portable exe is placed in protected directories.

## 3. Media Playback, Artwork Fallback & Artifact Completeness
- **Inline Steam-like Trailer & Screenshot Carousel**: Steam `appdetails` serves HLS v7 `.m3u8` master playlists (`hls_264_master.m3u8`) with separate video/audio streams that WPF `MediaElement` cannot decode. STLoader embeds `hls.min.js` as a resource and drives `Microsoft.Web.WebView2` for inline video playback alongside native screenshot viewing and a browser fallback button.
- **Poster Fallback**: Newer Steam apps use hashed asset paths (`header_alt_assets_*.jpg`) rather than legacy `library_600x900.jpg`. `PosterService` falls back cleanly to `HeaderImageUrl`, `header.jpg`, and `StoreTinyImageUrl` before showing the neutral title placeholder.
- **Missing Manifest Completion**: When a ZIP/Lua mirror provides `<AppID>.lua` containing `setManifestid(...)` without bundling `.manifest` files, `ArtifactService` automatically fetches the missing `{depotId}_{manifestId}.manifest` files from `ManifestHub` and writes them to `<SteamPath>\depotcache\` (and mirrors to `<SteamPath>\config\depotcache\` if that folder exists).

## 4. Target Directory Mapping, Load & Unload
- **Load**: Writes `<AppID>.lua` to `<SteamPath>\config\stplug-in\<AppID>.lua` (ensuring `addappid(<AppID>)`) and `*.manifest` to `<SteamPath>\depotcache\`. Streams timestamped live lines into the Confirm panel's **Processing Log**.
- **Unload**: Backs up `<AppID>.lua` and unshared `<DepotID>_<ManifestID>.manifest` files to `backups/YYYYMMDD-HHMMSS/` before deleting them, preserving manifests referenced by other loaded `.lua` scripts.

## 5. History, Settings, Auto-Update & Cloud Save/Achievement Sync
- **Settings Tab**: Centralizes Theme (`SystemDefault`/`Dark`/`Light`), Auto-Update check from GitHub (`AutoUpdateFromRepo`, **off by default**), Cloud Save & Achievement Auto-Sync (`AutoBackupSavesToCloud` + guided setup instructions), paths, and prerequisite re-check.
- **Loaded Per-Game Toggles**: `Loaded` view cards store per-AppID `SyncSaves`, `SyncAchievements`, and `SyncFiles` rules in `config.json` (`CloudBackup.PerAppRules`) without embedding OAuth credentials.
