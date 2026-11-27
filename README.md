# STLoader

Single-purpose Windows desktop utility for searching Steam titles by name or AppID, visually confirming the matching 2:3 game poster and optional trailer, loading or unloading `.lua` and `.manifest` artifacts into SteamTools / Steam directories, and backing up save data and achievements to a cloud-synced folder.

## Prerequisites

- Windows 10/11 x64
- .NET 8 SDK (or newer .NET SDK targeting `net8.0-windows`)
- Steam installed locally (auto-detected from the Windows Registry; SteamTools `hid.dll` + `config\stplug-in` supported)

## Build and Run

Run directly from source with one command:

```powershell
dotnet run --project src\STLoader
```

Run the unit test suite:

```powershell
dotnet test
```

Publish a portable self-contained single-file `STLoader.exe`:

```powershell
dotnet publish src\STLoader -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

Run the portable binary from `publish\STLoader.exe`. No installer is required.

## Features

- **Search & Sorting**: Debounced instant search (local cache first, remote fallback across Steam Store, `steamtools.site`, and SteamDB HTML) with **Relevance**, **Top**, **Newest**, and **Random** sort modes.
- **Confirm, Trailer & Load/Unload**: Visual 2:3 poster confirmation, Steam trailer preview/playback (`Play`, `Stop`, `Mute`, or `Browser` fallback), per-step progress, **Add / Load to Steam**, and **Unload** (safely backing up `.lua` and unshared `.manifest` files before removal).
- **History & Loaded Views**: Switch between **Results**, **History** (recently visited/loaded/unloaded games in `cache\history.json`), and **Loaded** (active `.lua` scripts in `<SteamPath>\config\stplug-in`).
- **Optional Cloud Save & Achievement Sync**: Auto-detects local OneDrive / Google Drive / Dropbox / iCloud folders (or accepts any custom folder or `rclone` remote) to back up and restore `<SteamPath>\userdata\<steam3Id>\<appId>\` saves and `<SteamPath>\appcache\stats\*_<appId>.bin` achievements.

## Keyboard Shortcuts

- `/` or `Ctrl+F`: Focus the search field and select text
- `Down` (in search): Move into the poster grid
- `Arrow keys`: Navigate the 2:3 poster grid
- `Enter`: Open the confirm panel for the selected game (and trigger Load when confirmed)
- `Esc`: Close the confirm panel or cloud sync bar, or clear the active search query

## Configuration (`config.json`)

On first run, `STLoader` copies `config.default.json` to `config.json` next to the executable and auto-detects `SteamPath` from:

1. `HKCU\Software\Valve\Steam\SteamPath` (and `SteamExe`)
2. `HKLM\SOFTWARE\WOW6432Node\Valve\Steam\InstallPath`
3. `HKLM\SOFTWARE\Valve\Steam\InstallPath`
4. Fallback: `C:\Program Files (x86)\Steam`

Configurable fields in `config.json`:

- `SteamPath`: Steam installation root (can also be changed via the top-bar `Change` button)
- `DownloadDir`, `CacheDir`, `BackupDir`, `LogDir`
- `ConnectTimeoutSeconds`, `RequestTimeoutSeconds`, `MaxRetries`, `RetryBaseDelayMs`, `SearchDebounceMs`
- `SearchCacheTtlMinutes`, `ArtifactProbeCacheTtlMinutes`, `MetadataCacheTtlMinutes`
- `SourceUrls`: Configurable endpoints for Steam Store search/featured/appdetails, `steamtools.site`, SteamDB HTML, Steam vertical posters, ManifestHub, and ZIP/Lua community mirrors.
- `CloudBackup`: Optional `Provider`, `SyncFolder`, `RcloneRemote`, `IncludeSaves`, `IncludeAchievements`, `IncludeLuaScript`.

## Where Files Land

- **Lua registration script**: `<SteamPath>\config\stplug-in\<AppID>.lua`
- **Depot manifests**: `<SteamPath>\depotcache\<DepotID>_<ManifestID>.manifest`
- **Overwrite & unload backups**: `backups\YYYYMMDD-HHMMSS\stplug-in\...` and `backups\YYYYMMDD-HHMMSS\depotcache\...`
- **Downloaded payloads**: `downloads\<AppID>\`
- **Disk caches**: `cache\catalog.json`, `cache\history.json`, `cache\search\`, `cache\probes\`, `cache\metadata\`, `cache\posters\`, `cache\artifacts\<AppID>\`, `cache\installed.json`
- **Cloud save & achievement snapshots**: `<CloudSyncFolder>\STLoader-CloudBackups\<AppID>\save-ach-<AppID>-<timestamp>.zip`
- **Plaintext logs**: `logs\stloader-YYYYMMDD.log`

## Offline / Firewall-Blocked Behavior

If outbound network access is disabled or blocked, `STLoader` does not hang or crash:

- Search falls back to `cache\search\` and `cache\catalog.json` and displays an `OFFLINE / FIREWALL BLOCKED - LOCAL CACHE MODE` indicator.
- Posters render a neutral dark placeholder containing the game title and AppID if not cached on disk.
- Installations fall back to validated local artifacts in `cache\artifacts\<AppID>\` if available, or report a clear failure message listing the exact error and log path.
