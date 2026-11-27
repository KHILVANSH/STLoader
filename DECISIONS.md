# Design & Engineering Decisions

This document records every assumption and pragmatic technical choice made while building **STLoader**.

## 1. Stack Selection: C# .NET 8 + WPF
- Chose **C# .NET 8 + WPF (`net8.0-windows`)** over Tauri + React to keep the portable Windows desktop deliverable self-contained with native Windows Registry integration, zero WebView2 runtime dependency surprises, direct `SocketsHttpHandler` control, and fast single-file publishing.
- Built a custom multi-resolution (`16`, `32`, `48`, `256`) geometric `.ico` (`src/STLoader/Assets/app.ico`) matching the dark `1px`-bordered file-manager palette instead of a stylized/AI-generated graphic.

## 2. Target Directory Mapping, Load & Unload
- SteamTools (`hid.dll`) reads app scripts from `<SteamPath>\config\stplug-in\<AppID>.lua` and depot manifests from `<SteamPath>\depotcache\<DepotID>_<ManifestID>.manifest`.
- **Load**: Writes `<AppID>.lua` to `<SteamPath>\config\stplug-in\` (verifying `addappid(<AppID>)` is present) and `*.manifest` to `<SteamPath>\depotcache\`. Any `.acf` file included in a community ZIP is routed to `<SteamPath>\steamapps\`, while synthetic `appmanifest_<AppID>.acf` files are deliberately **not** fabricated so Steam does not falsely mark un-downloaded game files as installed.
- **Unload**: Backs up `<AppID>.lua` and any unshared `<DepotID>_<ManifestID>.manifest` files to `backups/YYYYMMDD-HHMMSS/` before removing them. Manifests referenced by any other loaded `.lua` file in `config\stplug-in\` are preserved so shared redistributables are never broken.
- **No forced Steam process kill**: STLoader reports whether `steam.exe` is running rather than forcefully killing it.

## 3. Search Sources, Sorting, Metadata & Trailers
- **Local cache first**: Queries match `cache/search/<hash>.json` and `cache/catalog.json` before hitting remote endpoints.
- **Remote sources**: Steam Store Search JSON, `steamtools.site/search`, SteamDB HTML parser (treating Cloudflare `HTTP 403` as non-fatal), Steam `appdetails`, and Steam `featuredcategories` for empty-query `Top` / `Newest` / `Random` browsing.
- **Sorting**: Supports `Relevance` (Exact AppID > Exact Title > Prefix > Substring > Fuzzy), `Top` (recommendations count, Metacritic score, store rank), `Newest` (parsed release date descending, AppID fallback), and `Random` (Fisher-Yates shuffle).
- **Trailers**: `MetadataService` extracts `mp4` (if present) or `hls_h264` `.m3u8` stream URLs and thumbnails from Steam `appdetails` `movies`. Inline playback uses WPF `MediaElement` (muted by default) with a `Browser` fallback button if a host lacks codecs for HLS streams.

## 4. Artifact Sources & Validation
- **ManifestHub primary (`steamtoolsapp/ManifestHub`)**: Queries `git/trees/{appId}` and falls back to raw `{appId}.lua` + `setManifestid` parsing if GitHub REST API is rate-limited.
- **Mirror fallbacks**: `Skyapi`, `SushiTools`, `SteamAutoCracks/ManifestHub`, and `steamtools.site/download`.
- **Validation**: `ArtifactValidator` rejects empty payloads, unsupported extensions, HTML/JSON error pages, invalid ZIP headers, Lua files lacking SteamTools directives, and `.manifest` files lacking Steam manifest magic (`0x71F617D0` or `0x16349781`).

## 5. History & Optional Cloud Save / Achievement Sync
- **History**: `HistoryService` persists the 60 most recently viewed, loaded, or unloaded games in `cache/history.json`.
- **Cloud Sync**: Instead of embedding OAuth client secrets in a public repository, `CloudSaveService` auto-detects local cloud-synced folders (OneDrive, Google Drive Desktop, Dropbox, iCloud Drive), accepts any custom folder, and supports an optional `rclone` remote. Snapshots package `<SteamPath>\userdata\<steam3Id>\<appId>\` saves, `<SteamPath>\appcache\stats\*_<appId>.bin` achievement/stat binaries, and optional `<appId>.lua` scripts into timestamped ZIP archives, and restore them safely after backing up any existing local files.

## 6. UI & Interaction Choices
- **Single-accent dark theme**: Uses neutral dark surfaces (`#0D1015`–`#181D27`), `1px` borders (`#28303E`), `Segoe UI` `12px`/`13px` base typography, zero emojis, zero shadows, and `#2D7FF9` reserved for the primary action, active selection border, and progress indicators.
