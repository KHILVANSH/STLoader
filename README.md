# STLoader

**STLoader** is a fast, portable Windows x64 desktop tool (`C# .NET 8 + WPF`) for searching Steam games by title, AppID, or category, previewing 2:3 game posters, trailers, and screenshots, loading or unloading `.lua` and `.manifest` artifacts into SteamTools / Steam directories, and backing up save games and achievements to cloud storage.

[![Latest Release](https://img.shields.io/github/v/release/KHILVANSH/STLoader)](https://github.com/KHILVANSH/STLoader/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-1E90FF)](https://github.com/KHILVANSH/STLoader/releases)

## Download Portable Executable

Download the standalone single-file `STLoader.exe` from the [GitHub Releases](https://github.com/KHILVANSH/STLoader/releases/latest) page. No installer is required.

If launched from a read-only folder, STLoader automatically stores `config.json`, caches, downloads, backups, and logs under `%LocalAppData%\STLoader`.

## Key Features

- **Lag-Free Debounced Search & Loader**: Waits until you pause typing (or press `Enter` immediately) while displaying a `"Looking for matching games..."` loader, backed by an in-memory + disk cache and multi-source fallback (`Steam Store`, `steamtools.site`, `SteamDB`).
- **Search By Category**: Browse Steam genres (`Action`, `RPG`, `Strategy`, `Simulation`, `Adventure`, `Indie`, `Racing`, `Horror`, `Multiplayer`, `Open World`, `Survival`, `Singleplayer`) with tinted preview cards and descriptions.
- **Themed Sorting**: Dark & Light mode `Sort` dropdown supporting **Relevance**, **Top**, **Newest**, and **Random** (`Shuffle`).
- **NSFW Filter (Off by Default)**: Hides Adult-Only / explicit NSFW results (`Steam content descriptors 3 & 4`) by default and prompts you to toggle the setting only when you explicitly search for NSFW content.
- **Steam-Like Media Carousel & Expanded Lightbox**: Watch HLS/MP4 trailers inline via `Microsoft Edge WebView2` + embedded `hls.js` and flip through screenshots with large `< Previous` / `Next >` buttons, `Expand Larger` lightbox view, mouse Back/Forward (`XButton1`/`XButton2`), and horizontal mouse tilt / side-scroll.
- **Load, Unload & Fluid Processing Logs**: Validates `.lua` and `.manifest` magic headers, creates timestamped overwrite backups (`backups\YYYYMMDD-HHMMSS\`), complements missing `.manifest` dependencies, streams live timestamped processing logs, and safely unloads games while preserving shared depot manifests.
- **History & Loaded Views**: Track recently visited/loaded/unloaded games under **History**, and manage active `.lua` games under **Loaded** with per-game **Saves**, **Ach**, and **Files** cloud backup toggles.
- **Optional Cloud Save & Achievement Backup**: Auto-detects OneDrive, Google Drive Desktop, Dropbox, and iCloud folders (plus custom folders or `rclone` remotes) to snapshot and restore `userdata` saves and `appcache\stats` achievement binaries.
- **Settings, Themes, Update Toast, Repair & Prerequisites**:
  - `SystemDefault` (default), `Dark` (`#0D0D0D` neon-accented wavy backdrop), and `Light` (icy-blue wavy backdrop) themes.
  - First-launch prerequisite checker (`.NET 8.0 Desktop Runtime`, `Steam`, `SteamTools`, `Edge WebView2`) with official download links.
  - **Steam & SteamTools Repair Suite** in Settings: scans for missing `hid.dll`, misplaced `.lua` files in `depotcache`, corrupt `.lua`/`.manifest` files, missing `addappid()`, missing manifest refs, `steam.cfg` conflicts, clears stale Steam `appcache`/`httpcache`, restarts Steam cleanly, triggers `steam://flushconfig`, adds Windows Defender exclusion, repairs SteamTools loader, and unpacks SteamStub DRM (Error 54 via Steamless).
  - `Auto-update check from GitHub repo` (**off by default**) and dismissible top-right update toast notification.
  - **In-App Feedback & Bug Reports**: Built-in Feedback dialog supporting a configurable Cloudflare Worker proxy ([docs/feedback-worker](docs/feedback-worker/README.md)) so users can submit GitHub Issues without a GitHub account or embedding tokens in the exe.
  - Dedicated **Credits** section in Settings.

## Keyboard & Mouse Controls

- `/` or `Ctrl+F`: Focus search and select text
- `Enter` (in search): Skip pause delay and search immediately (or open selected game)
- `Arrow keys`: Navigate the 2:3 poster grid (and left/right in expanded media viewer)
- `Mouse Back / Forward (XButton1 / XButton2)`: Navigate Previous/Next media or back out of panels
- `Mouse Wheel / Horizontal Tilt`: Side-scroll the media thumbnail strip and step media
- `Esc`: Close expanded media, confirm panel, cloud sync bar, or sub-views

## Build from Source

Prerequisites: Windows 10/11 x64 and [.NET 8+ SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0).

```powershell
# Run from source
dotnet run --project src\STLoader

# Run unit tests
dotnet test STLoader.sln -c Release

# Publish standalone single-file executable
dotnet publish src\STLoader -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

## Where Files Land

- **Lua scripts**: `<SteamPath>\config\stplug-in\<AppID>.lua`
- **Depot manifests**: `<SteamPath>\depotcache\<DepotID>_<ManifestID>.manifest`
- **Overwrite & unload backups**: `backups\YYYYMMDD-HHMMSS\`
- **Caches & history**: `cache\catalog.json`, `cache\history.json`, `cache\search\`, `cache\metadata\`, `cache\posters\`, `cache\artifacts\`
- **Cloud backups**: `<CloudSyncFolder>\STLoader-CloudBackups\<AppID>\save-ach-<AppID>-<timestamp>.zip`
- **Plaintext logs**: `logs\stloader-YYYYMMDD.log`
