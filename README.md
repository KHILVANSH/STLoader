# STLoader

Single-purpose Windows desktop utility for searching Steam titles by name or AppID, visually confirming the matching 2:3 game poster, Steam-style trailer/screenshot carousel, loading or unloading `.lua` and `.manifest` artifacts into SteamTools / Steam directories, and backing up save data and achievements to cloud storage.

## Prerequisites

Checked automatically on first launch (`PrerequisiteDialog`), with direct links to official websites:

- Windows 10/11 x64
- .NET 8.0 Desktop Runtime (x64) — https://dotnet.microsoft.com/en-us/download/dotnet/8.0
- Steam Client — https://store.steampowered.com/about/
- SteamTools (`hid.dll` + `config\stplug-in`) — https://www.steamtools.net/
- Microsoft Edge WebView2 Runtime (recommended for inline HLS trailer playback) — https://developer.microsoft.com/en-us/microsoft-edge/webview2/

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

Run the portable binary from `publish\STLoader.exe`. No installer is required. If launched from a read-only folder, configuration, caches, downloads, backups, and logs automatically fall back to `%LocalAppData%\STLoader`.

## Features

- **Search & Themed Sorting**: Debounced instant search (local cache first, remote fallback across Steam Store, `steamtools.site`, and SteamDB HTML) with themed dropdown sorting for **Relevance**, **Top**, **Newest**, and **Random** (`Shuffle`).
- **Steam-Style Media & Fluid Logs**: Confirm panel renders a Steam-style carousel for trailers (inline HLS/MP4 playback via WebView2 + embedded `hls.js`, plus browser fallback) and screenshots, alongside live timestamped **Processing Logs** during Load/Unload.
- **Load & Unload**: Writes `<AppID>.lua` into `<SteamPath>\config\stplug-in\` and complements/writes `*.manifest` into `<SteamPath>\depotcache\` (plus `config\depotcache\` if present). Unloading safely backs up and removes `.lua` and unshared `.manifest` files without breaking shared depots.
- **History & Loaded Views**: View recently visited/loaded/unloaded games under **History**, and manage active `.lua` apps under **Loaded** with per-game **Saves**, **Ach**, and **Files** cloud sync toggles.
- **Settings**:
  - **Theme**: `SystemDefault` (default), `Dark` (neon-accented `#0D0D0D` wavy backdrop), or `Light` (icy-blue wavy backdrop).
  - **Cloud Save & Achievement Auto-Sync**: Optional automatic backup on Load/Unload with guided setup for OneDrive, Google Drive Desktop, Dropbox, iCloud Drive, custom folder, or `rclone`.
  - **Auto-Update from Repo**: Disabled (`false`) by default; toggleable in Settings with manual `"Check Now"`.

## Keyboard Shortcuts

- `/` or `Ctrl+F`: Focus the search field and select text
- `Down` (in search): Move into the poster grid
- `Arrow keys`: Navigate the 2:3 poster grid
- `Enter`: Open the confirm panel for the selected game (and trigger Load when confirmed)
- `Esc`: Close the confirm panel, cloud sync bar, or Settings tab, or clear the active search query
